namespace FloodPulse.Business.Interfaces;

public class PointSeries
{
    public double?[] Values { get; set; } = Array.Empty<double?>();
}

public class GridFetchResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public List<DateTime> Times { get; set; } = new();

    /// <summary>İstek noktalarıyla aynı sırada.</summary>
    public List<PointSeries> Series { get; set; } = new();

    public static GridFetchResult Fail(string error) => new() { Success = false, Error = error };
}

public interface IPrecipitationGridProvider
{
    string SourceName { get; }

    Task<GridFetchResult> GetHourlyAsync(
        IReadOnlyList<(double Lat, double Lng)> points, int pastDays, int forecastDays, CancellationToken ct = default);
}
