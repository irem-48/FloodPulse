namespace FloodPulse.Entities.DTOs;

public class PrecipitationCellDto
{
    public double Lat { get; set; }
    public double Lng { get; set; }

    /// <summary>Saatlik yağış (mm), Times ile aynı sırada. Null = veri yok (0 mm DEĞİL).</summary>
    public double?[] Values { get; set; } = Array.Empty<double?>();
}

public class PrecipitationMapDto
{
    public DateTime GeneratedAtUtc { get; set; }
    public bool Stale { get; set; }
    public string? Message { get; set; }
    public string Source { get; set; } = string.Empty;
    public double StepDegrees { get; set; }

    /// <summary>UTC saat damgaları. Değer, damgadan ÖNCEKİ bir saatin toplam yağışıdır.</summary>
    public List<DateTime> Times { get; set; } = new();
    public List<PrecipitationCellDto> Cells { get; set; } = new();
}
