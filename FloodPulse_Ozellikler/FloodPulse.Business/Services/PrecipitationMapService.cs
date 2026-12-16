using FloodPulse.Business.Common;
using FloodPulse.Business.Configuration;
using FloodPulse.Business.Interfaces;
using FloodPulse.Entities.DTOs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FloodPulse.Business.Services;

/// <summary>
/// Pilot bölge üzerinde düzenli bir ızgara oluşturur, her nokta için saatlik yağışı (dünden yarına, 72 saat) tek seferde çeker
/// ve sunucuda önbelleğe alır. Tüm kullanıcılar aynı önbelleği paylaşır; böylece kullanıcı sayısı API harcamasını artırmaz.
/// </summary>
public class PrecipitationMapService : IPrecipitationMapService
{
    private const int ChunkSize = 100;          // Open-Meteo tek istekte çok konumu destekler
    private const double MinStep = 0.15;
    private const double MaxStep = 1.0;
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromMinutes(2);

    // Paylaşılan (statik) önbellek: servis scoped olsa da veri tüm istekler için ortaktır.
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static PrecipitationMapDto? _cache;
    private static DateTime _cachedAtUtc;
    private static DateTime _lastFailureUtc;
    private static string? _lastError;

    private readonly IPrecipitationGridProvider _provider;
    private readonly IPilotRegion _pilot;
    private readonly WeatherMapOptions _options;
    private readonly ILogger<PrecipitationMapService> _logger;

    public PrecipitationMapService(
        IPrecipitationGridProvider provider, IPilotRegion pilot, IOptions<WeatherMapOptions> options,
        ILogger<PrecipitationMapService> logger)
    {
        _provider = provider;
        _pilot = pilot;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<ServiceResult<PrecipitationMapDto>> GetAsync(CancellationToken ct = default)
    {
        var ttl = TimeSpan.FromMinutes(Math.Clamp(_options.CacheMinutes, 5, 360));

        var cached = _cache;
        if (cached is not null && DateTime.UtcNow - _cachedAtUtc < ttl)
            return ServiceResult<PrecipitationMapDto>.Ok(cached);

        await Gate.WaitAsync(ct);
        try
        {
            cached = _cache;
            if (cached is not null && DateTime.UtcNow - _cachedAtUtc < ttl)
                return ServiceResult<PrecipitationMapDto>.Ok(cached);

            // Kaynak yakın zamanda hata verdiyse her istekte tekrar yüklenme (kaynağı yormamak için kısa bekleme)
            if (DateTime.UtcNow - _lastFailureUtc < FailureBackoff)
                return Stale(cached, _lastError ?? "Veri kaynağına ulaşılamıyor.");

            var fetched = await FetchAsync(ct);
            if (fetched.Succeeded)
            {
                _cache = fetched.Data;
                _cachedAtUtc = DateTime.UtcNow;
                return fetched;
            }

            _lastFailureUtc = DateTime.UtcNow;
            _lastError = fetched.Errors.FirstOrDefault();
            return Stale(cached, _lastError ?? "Veri kaynağına ulaşılamıyor.");
        }
        finally
        {
            Gate.Release();
        }
    }

    private static ServiceResult<PrecipitationMapDto> Stale(PrecipitationMapDto? cached, string error)
    {
        if (cached is null) return ServiceResult<PrecipitationMapDto>.Fail(error);

        // Önbellekteki eski veriyi, "güncel değil" işaretiyle göster
        return ServiceResult<PrecipitationMapDto>.Ok(new PrecipitationMapDto
        {
            GeneratedAtUtc = cached.GeneratedAtUtc,
            Stale = true,
            Message = $"Veri kaynağına ulaşılamadı ({error}); önceki veriler gösteriliyor.",
            Source = cached.Source,
            StepDegrees = cached.StepDegrees,
            Times = cached.Times,
            Cells = cached.Cells
        });
    }

    private async Task<ServiceResult<PrecipitationMapDto>> FetchAsync(CancellationToken ct)
    {
        var step = Math.Clamp(_options.GridStepDegrees, MinStep, MaxStep);
        var points = BuildGrid(_pilot.Zones, step);
        if (points.Count == 0) return ServiceResult<PrecipitationMapDto>.Fail("Pilot bölge tanımlı değil.");

        List<DateTime>? times = null;
        var cells = new List<PrecipitationCellDto>(points.Count);

        for (var i = 0; i < points.Count; i += ChunkSize)
        {
            var chunk = points.Skip(i).Take(ChunkSize).ToList();
            var result = await _provider.GetHourlyAsync(chunk, pastDays: 1, forecastDays: 2, ct);
            if (!result.Success) return ServiceResult<PrecipitationMapDto>.Fail(result.Error ?? "Bilinmeyen hata.");

            times ??= result.Times;
            if (result.Times.Count != times.Count || result.Series.Count != chunk.Count)
                return ServiceResult<PrecipitationMapDto>.Fail("Veri kaynağı tutarsız bir yanıt döndürdü.");

            for (var j = 0; j < chunk.Count; j++)
            {
                var series = result.Series[j].Values;
                if (series.Length != times.Count) continue;

                cells.Add(new PrecipitationCellDto
                {
                    Lat = chunk[j].Lat,
                    Lng = chunk[j].Lng,
                    // Geçersiz değerler null (veri yok) olur; asla 0'a çevrilmez
                    Values = series.Select(EnvironmentalCalculator.Normalize).ToArray()
                });
            }
        }

        _logger.LogInformation("Yağış haritası verisi yenilendi: {Cells} hücre, {Hours} saat.", cells.Count, times?.Count ?? 0);

        return ServiceResult<PrecipitationMapDto>.Ok(new PrecipitationMapDto
        {
            GeneratedAtUtc = DateTime.UtcNow,
            Source = _provider.SourceName,
            StepDegrees = step,
            Times = times ?? new List<DateTime>(),
            Cells = cells
        });
    }

    /// <summary>
    /// Pilot bölge kutularının dış sınırını kapsayan, adım katlarına hizalı düzenli ızgara (hücre merkezleri).
    /// </summary>
    public static List<(double Lat, double Lng)> BuildGrid(IEnumerable<PilotZone> zones, double step)
    {
        var list = zones.ToList();
        var points = new List<(double, double)>();
        if (list.Count == 0 || step <= 0) return points;

        var minLat = list.Min(z => z.MinLatitude);
        var maxLat = list.Max(z => z.MaxLatitude);
        var minLng = list.Min(z => z.MinLongitude);
        var maxLng = list.Max(z => z.MaxLongitude);

        var latStart = Math.Floor(minLat / step) * step;
        var lngStart = Math.Floor(minLng / step) * step;

        for (var i = 0; ; i++)
        {
            var lat = Math.Round(latStart + i * step, 4);
            if (lat > maxLat + step / 2) break;

            for (var k = 0; ; k++)
            {
                var lng = Math.Round(lngStart + k * step, 4);
                if (lng > maxLng + step / 2) break;
                points.Add((lat, lng));
            }
        }

        return points;
    }
}
