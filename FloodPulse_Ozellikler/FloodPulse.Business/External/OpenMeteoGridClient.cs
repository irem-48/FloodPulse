using System.Globalization;
using System.Text.Json;
using FloodPulse.Business.Interfaces;
using Microsoft.Extensions.Logging;

namespace FloodPulse.Business.External;

/// <summary>
/// Open-Meteo Forecast API: birden çok konum için tek istekte saatlik yağış (geçmiş + tahmin).
/// Veri CC BY 4.0 lisanslıdır; arayüzde atıf verilmelidir. Ücretsiz katman yalnızca ticari olmayan kullanım içindir.
/// </summary>
public class OpenMeteoGridClient : IPrecipitationGridProvider
{
    private const string ForecastBase = "https://api.open-meteo.com/v1/forecast";

    private readonly HttpClient _http;
    private readonly ILogger<OpenMeteoGridClient> _logger;

    public OpenMeteoGridClient(HttpClient http, ILogger<OpenMeteoGridClient> logger)
    {
        _http = http;
        _logger = logger;
    }

    public string SourceName => "Open-Meteo";

    public async Task<GridFetchResult> GetHourlyAsync(
        IReadOnlyList<(double Lat, double Lng)> points, int pastDays, int forecastDays, CancellationToken ct = default)
    {
        if (points.Count == 0) return GridFetchResult.Fail("Nokta listesi boş.");

        var lats = string.Join(",", points.Select(p => p.Lat.ToString("0.00", CultureInfo.InvariantCulture)));
        var lngs = string.Join(",", points.Select(p => p.Lng.ToString("0.00", CultureInfo.InvariantCulture)));
        var url = string.Format(CultureInfo.InvariantCulture,
            "{0}?latitude={1}&longitude={2}&hourly=precipitation&past_days={3}&forecast_days={4}&timezone=GMT",
            ForecastBase, lats, lngs, pastDays, forecastDays);

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                using var response = await _http.GetAsync(url, ct);
                var body = await response.Content.ReadAsStringAsync(ct);

                if (response.IsSuccessStatusCode) return ParseResponse(body, points.Count);

                var status = (int)response.StatusCode;
                if (status == 429) return GridFetchResult.Fail("Veri kaynağı istek sınırına ulaştı, daha sonra tekrar deneyin.");
                if (status >= 500 && attempt < 2) { await Task.Delay(700, ct); continue; }
                return GridFetchResult.Fail($"Veri kaynağı hata döndürdü (HTTP {status}).");
            }
            catch (HttpRequestException ex)
            {
                _logger.LogWarning(ex, "Open-Meteo ızgara isteği başarısız (deneme {Attempt}).", attempt);
                if (attempt < 2) { await Task.Delay(700, ct); continue; }
                return GridFetchResult.Fail("Veri kaynağına bağlanılamadı.");
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Open-Meteo ızgara isteği zaman aşımına uğradı (deneme {Attempt}).", attempt);
                if (attempt < 2) continue;
                return GridFetchResult.Fail("Veri kaynağı zamanında yanıt vermedi.");
            }
        }

        return GridFetchResult.Fail("Veri kaynağına ulaşılamadı.");
    }

    /// <summary>
    /// Yanıtı çözümler. Çok konumlu istekte yanıt bir dizi, tek konumda bir nesnedir; ikisi de desteklenir.
    /// Test edilebilsin diye genel (public) ve statiktir.
    /// </summary>
    public static GridFetchResult ParseResponse(string json, int expectedPoints)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.True)
            {
                var reason = root.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                return GridFetchResult.Fail(reason ?? "Veri kaynağı hata bildirdi.");
            }

            var elements = root.ValueKind == JsonValueKind.Array
                ? root.EnumerateArray().ToList()
                : new List<JsonElement> { root };

            if (elements.Count != expectedPoints)
                return GridFetchResult.Fail("Veri kaynağı beklenenden farklı sayıda konum döndürdü.");

            var result = new GridFetchResult { Success = true };

            foreach (var el in elements)
            {
                if (!el.TryGetProperty("hourly", out var hourly) ||
                    !hourly.TryGetProperty("time", out var times) ||
                    !hourly.TryGetProperty("precipitation", out var precs) ||
                    times.ValueKind != JsonValueKind.Array || precs.ValueKind != JsonValueKind.Array ||
                    times.GetArrayLength() != precs.GetArrayLength())
                    return GridFetchResult.Fail("Veri kaynağı beklenmeyen bir yanıt döndürdü.");

                if (result.Times.Count == 0)
                {
                    foreach (var t in times.EnumerateArray())
                    {
                        if (!DateTime.TryParse(t.GetString(), CultureInfo.InvariantCulture,
                                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                            return GridFetchResult.Fail("Veri kaynağı zaman bilgisi çözümlenemedi.");
                        result.Times.Add(parsed);
                    }
                }
                else if (times.GetArrayLength() != result.Times.Count)
                {
                    return GridFetchResult.Fail("Veri kaynağı tutarsız zaman serileri döndürdü.");
                }

                var values = new double?[precs.GetArrayLength()];
                var index = 0;
                foreach (var p in precs.EnumerateArray())
                    values[index++] = p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null;

                result.Series.Add(new PointSeries { Values = values });
            }

            return result;
        }
        catch (JsonException)
        {
            return GridFetchResult.Fail("Veri kaynağı yanıtı çözümlenemedi.");
        }
    }
}
