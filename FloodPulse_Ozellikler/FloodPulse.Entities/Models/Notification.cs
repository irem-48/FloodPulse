using FloodPulse.Entities.Enums;

namespace FloodPulse.Entities.Models;

/// <summary>Yetkili kullanıcılara yayınlanan uygulama içi bildirim. Okundu bilgisi kullanıcı başına NotificationRead'de tutulur.</summary>
public class Notification
{
    public int Id { get; set; }
    public NotificationType Type { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;

    public int? ReportId { get; set; }
    public Report? Report { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class NotificationRead
{
    public int NotificationId { get; set; }
    public Notification Notification { get; set; } = null!;

    public string UserId { get; set; } = string.Empty;
    public DateTime ReadAt { get; set; } = DateTime.UtcNow;
}
