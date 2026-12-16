using FloodPulse.Business.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FloodPulse.Web.Controllers;

/// <summary>Yağış haritası: oturum açmış her kullanıcıya açıktır (hava verisi kişisel veri içermez).</summary>
[Authorize]
public class WeatherMapController : Controller
{
    private readonly IPrecipitationMapService _map;

    public WeatherMapController(IPrecipitationMapService map) => _map = map;

    [HttpGet]
    public IActionResult Index() => View();

    // Harita sayfasının JavaScript'i bu uç noktadan ızgara verisini çeker. Veri sunucuda önbelleğe alınır.
    [HttpGet]
    public async Task<IActionResult> Data()
    {
        var result = await _map.GetAsync(HttpContext.RequestAborted);
        if (!result.Succeeded)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = string.Join(" ", result.Errors) });

        Response.Headers["Cache-Control"] = "private, max-age=60";
        return Json(result.Data);
    }
}
