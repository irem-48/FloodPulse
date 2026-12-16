using System.Globalization;
using System.Text.Json;
using FloodPulse.Business.Common;
using FloodPulse.Business.Configuration;
using FloodPulse.Business.Interfaces;
using FloodPulse.DataAccess.Context;
using FloodPulse.Entities.DTOs;
using FloodPulse.Entities.Enums;
using FloodPulse.Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FloodPulse.Business.Services;

public class RiskAnalysisService : IRiskAnalysisService
{
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(30); // art arda tıklamada yinelenen kayıt üretme
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    private readonly ApplicationDbContext _db;
    private readonly IEnvironmentalDataService _environmental;
    private readonly RiskOptions _options;
    private readonly ILogger<RiskAnalysisService> _logger;

    public RiskAnalysisService(
        ApplicationDbContext db,
        IEnvironmentalDataService environmental,
        IOptions<RiskOptions> options,
        ILogger<RiskAnalysisService> logger)
    {
        _db = db;
        _environmental = environmental;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<ServiceResult<RiskAnalysisDto>> AnalyzeAsync(int reportId, string userId, CancellationToken ct = default)
    {
        var report = await _db.Reports.AsNoTracking()
            .Where(r => r.Id == reportId)
            .Select(r => new { r.Id, r.UserId, r.Latitude, r.Longitude, r.EventDate, r.EventType, r.Status })
            .FirstOrDefaultAsync(ct);

        if (report is null) return ServiceResult<RiskAnalysisDto>.Fail("Bildirim bulunamadı.");
        if (report.Status == ReportStatus.Rejected)
            return ServiceResult<RiskAnalysisDto>.Fail("Reddedilmiş bildirim için risk analizi yapılmaz. Gerekirse önce incelemeye geri alın.");

        var latest = await _db.RiskAnalyses.AsNoTracking()
            .Where(a => a.ReportId == reportId)
            .OrderByDescending(a => a.AnalyzedAt).ThenByDescending(a => a.Id)
            .FirstOrDefaultAsync(ct);
        if (latest is not null && DateTime.UtcNow - latest.AnalyzedAt < MinInterval)
            return ServiceResult<RiskAnalysisDto>.Ok(await MapAsync(latest, includeDetails: true, ct));

        // Çevresel veri (önbellek kurallarına göre; gerekirse dış kaynaktan çekilir)
        var env = await _environmental.GetSummaryForReportAsync(reportId, forceRefresh: false, ct);

        var verifiedNearby = await CountVerifiedNearbyAsync(report.Id, report.Latitude, report.Longitude, report.EventDate, ct);
        var reporters = await CountNearbyReportersAsync(report.Id, report.UserId, report.Latitude, report.Longitude, report.EventDate, ct);

        var inputs = new RiskInputs
        {
            Rain6hMm = env?.Last6h.SumMm,
            Rain24hMm = env?.Last24h.SumMm,
            MaxHourlyMm = env?.MaxHourlyMm24h,
            RainMissingHours = env?.Last48h.MissingHours ?? 0,
            EnvironmentalStatus = env?.Status ?? EnvironmentalStatus.Unavailable,
            VerifiedNearbyCount = verifiedNearby,
            NearbyReporterCount = reporters,
            EventType = report.EventType,
            ReportStatus = report.Status
        };

        var calc = RiskCalculator.Calculate(inputs, _options);

        var details = new RiskDetailsDto
        {
            ModelVersion = RiskOptions.ModelVersion,
            Factors = calc.Factors,
            Warnings = calc.Warnings,
            EnvironmentalStatus = env?.Status.ToString(),
            EnvironmentalSource = env is { Status: EnvironmentalStatus.Available or EnvironmentalStatus.Partial } ? env.SourceName : null,
            EnvironmentalFetchedAtUtc = env?.FetchedAtUtc,
            EnvironmentalWindowEndLocal = env?.WindowEndLocal,
            ReportStatusAtAnalysis = report.Status.ToString()
        };

        var entity = new RiskAnalysis
        {
            ReportId = reportId,
            RiskScore = calc.Score,
            RiskLevel = calc.Level,
            Explanation = Truncate(calc.Explanation, 2000),
            AnalyzedAt = DateTime.UtcNow,
            ModelVersion = RiskOptions.ModelVersion,
            DetailsJson = JsonSerializer.Serialize(details),
            AnalyzedByUserId = userId
        };

        _db.RiskAnalyses.Add(entity);

        // Bildirim yalnızca Kritik seviyeye İLK çıkışta düşer; aynı bildirimin tekrar analizlerinde yinelenmez.
        if (calc.Level == RiskLevel.Critical && latest?.RiskLevel != RiskLevel.Critical)
        {
            _db.Notifications.Add(new Notification
            {
                Type = NotificationType.CriticalRisk,
                Title = "Acil öncelikli: kritik risk",
                Message = $"Bildirim #{reportId} kritik risk seviyesinde değerlendirildi (puan {calc.Score.ToString("0.0", Tr)}).",
                ReportId = reportId,
                CreatedAt = DateTime.UtcNow
            });
        }

        await _db.SaveChangesAsync(ct);

        _logger.LogInformation("Risk analizi kaydedildi: rapor {ReportId}, puan {Score}, seviye {Level}, kullanıcı {UserId}",
            reportId, calc.Score, calc.Level, userId);
        return ServiceResult<RiskAnalysisDto>.Ok(await MapAsync(entity, includeDetails: true, ct));
    }

    public async Task<RiskAnalysisDto?> GetLatestAsync(int reportId, CancellationToken ct = default)
    {
        var entity = await _db.RiskAnalyses.AsNoTracking()
            .Where(a => a.ReportId == reportId)
            .OrderByDescending(a => a.AnalyzedAt).ThenByDescending(a => a.Id)
            .FirstOrDefaultAsync(ct);

        return entity is null ? null : await MapAsync(entity, includeDetails: true, ct);
    }

    public async Task<List<RiskAnalysisDto>> GetHistoryAsync(int reportId, int take = 5, CancellationToken ct = default)
    {
        var rows = await _db.RiskAnalyses.AsNoTracking()
            .Where(a => a.ReportId == reportId)
            .OrderByDescending(a => a.AnalyzedAt).ThenByDescending(a => a.Id)
            .Take(Math.Clamp(take, 1, 20))
            .Select(a => new RiskAnalysisDto
            {
                Id = a.Id,
                ReportId = a.ReportId,
                RiskScore = a.RiskScore,
                RiskLevel = a.RiskLevel,
                Explanation = a.Explanation,
                AnalyzedAt = a.AnalyzedAt,
                ModelVersion = a.ModelVersion
            })
            .ToListAsync(ct);

        foreach (var r in rows) r.SuggestedPriority = RiskCalculator.PriorityFor(r.RiskLevel);
        return rows;
    }

    // H: yakın çevrede, bu olaydan ÖNCE yaşanmış doğrulanmış olay sayısı
    private async Task<int> CountVerifiedNearbyAsync(int reportId, double lat, double lng, DateTime eventDate, CancellationToken ct)
    {
        var box = GeoMath.BoundingBox(lat, lng, _options.HistoryRadiusKm);
        var from = eventDate.AddDays(-_options.HistoryDays);

        var candidates = await _db.Reports.AsNoTracking()
            .Where(r => r.Id != reportId
                        && r.Latitude >= box.MinLat && r.Latitude <= box.MaxLat
                        && r.Longitude >= box.MinLng && r.Longitude <= box.MaxLng
                        && r.EventDate < eventDate && r.EventDate >= from
                        && (r.Status == ReportStatus.Verified || r.Status == ReportStatus.InProgress || r.Status == ReportStatus.Resolved))
            .Select(r => new { r.Latitude, r.Longitude })
            .ToListAsync(ct);

        return candidates.Count(c => GeoMath.DistanceKm(lat, lng, c.Latitude, c.Longitude) <= _options.HistoryRadiusKm);
    }

    // B: yakın çevre ve zaman aralığındaki FARKLI kullanıcıların bildirimleri (reddedilenler hariç).
    // Aynı kullanıcının tekrar bildirimleri sayılmaz; böylece tek kişi puanı şişiremez.
    private async Task<int> CountNearbyReportersAsync(int reportId, string userId, double lat, double lng, DateTime eventDate, CancellationToken ct)
    {
        var box = GeoMath.BoundingBox(lat, lng, _options.ReportsRadiusKm);
        var from = eventDate.AddHours(-_options.ReportsWindowHours);
        var to = eventDate.AddHours(_options.ReportsWindowHours);

        var candidates = await _db.Reports.AsNoTracking()
            .Where(r => r.Id != reportId && r.UserId != userId
                        && r.Status != ReportStatus.Rejected
                        && r.Latitude >= box.MinLat && r.Latitude <= box.MaxLat
                        && r.Longitude >= box.MinLng && r.Longitude <= box.MaxLng
                        && r.EventDate >= from && r.EventDate <= to)
            .Select(r => new { r.UserId, r.Latitude, r.Longitude })
            .ToListAsync(ct);

        return candidates
            .Where(c => GeoMath.DistanceKm(lat, lng, c.Latitude, c.Longitude) <= _options.ReportsRadiusKm)
            .Select(c => c.UserId)
            .Distinct()
            .Count();
    }

    private async Task<RiskAnalysisDto> MapAsync(RiskAnalysis a, bool includeDetails, CancellationToken ct)
    {
        RiskDetailsDto? details = null;
        if (includeDetails && !string.IsNullOrWhiteSpace(a.DetailsJson))
        {
            try { details = JsonSerializer.Deserialize<RiskDetailsDto>(a.DetailsJson); }
            catch (JsonException ex) { _logger.LogWarning(ex, "Risk analizi ayrıntıları okunamadı (analiz {Id}).", a.Id); }
        }

        string? analyst = null;
        if (!string.IsNullOrEmpty(a.AnalyzedByUserId))
            analyst = await _db.Users.AsNoTracking().Where(u => u.Id == a.AnalyzedByUserId).Select(u => u.FullName).FirstOrDefaultAsync(ct);

        return new RiskAnalysisDto
        {
            Id = a.Id,
            ReportId = a.ReportId,
            RiskScore = a.RiskScore,
            RiskLevel = a.RiskLevel,
            SuggestedPriority = RiskCalculator.PriorityFor(a.RiskLevel),
            Explanation = a.Explanation,
            AnalyzedAt = a.AnalyzedAt,
            ModelVersion = a.ModelVersion,
            AnalyzedByName = analyst,
            Details = details
        };
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
