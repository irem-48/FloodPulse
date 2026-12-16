namespace FloodPulse.Business.Configuration;

public class WeatherMapOptions
{
    public const string SectionName = "WeatherMap";

    /// <summary>
    /// Izgara aralığı (derece). 0,2° ≈ 20 km. Veri kaynağının model çözünürlüğü zaten bu mertebededir.
    /// Her yenilemede nokta sayısı kadar API çağrısı harcanır (ücretsiz sınır: günde 10.000); bu yüzden alt sınır 0,15°'dir.
    /// </summary>
    public double GridStepDegrees { get; set; } = 0.2;

    /// <summary>Sunucuda önbellek süresi (dakika). Tüm kullanıcılar aynı veriyi paylaşır.</summary>
    public int CacheMinutes { get; set; } = 45;
}
