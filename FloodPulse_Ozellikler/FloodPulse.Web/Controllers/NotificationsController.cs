using System.Security.Claims;
using FloodPulse.Business.Interfaces;
using FloodPulse.Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FloodPulse.Web.Controllers;

[Authorize(Roles = Roles.Staff)]
public class NotificationsController : Controller
{
    private readonly INotificationService _notifications;

    public NotificationsController(INotificationService notifications) => _notifications = notifications;

    private string CurrentUserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    // Tarayıcı bu uç noktayı düzenli aralıklarla yoklar (çan simgesi, rozet ve açılır bildirimler için).
    [HttpGet]
    public async Task<IActionResult> Summary()
    {
        var s = await _notifications.GetSummaryAsync(CurrentUserId, 15, HttpContext.RequestAborted);

        Response.Headers["Cache-Control"] = "no-store";
        return Json(new
        {
            unreadCount = s.UnreadCount,
            maxId = s.MaxId,
            items = s.Items.Select(i => new
            {
                id = i.Id,
                type = i.Type.ToString(),
                title = i.Title,
                message = i.Message,
                reportId = i.ReportId,
                createdAtUtc = DateTime.SpecifyKind(i.CreatedAtUtc, DateTimeKind.Utc),
                isRead = i.IsRead
            })
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Read(int id)
    {
        await _notifications.MarkReadAsync(CurrentUserId, id, HttpContext.RequestAborted);
        return NoContent();
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ReadAll()
    {
        await _notifications.MarkAllReadAsync(CurrentUserId, HttpContext.RequestAborted);
        return NoContent();
    }
}
