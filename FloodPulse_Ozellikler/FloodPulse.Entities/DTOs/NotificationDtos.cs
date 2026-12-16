using FloodPulse.Entities.Enums;

namespace FloodPulse.Entities.DTOs;

public class NotificationItemDto
{
    public int Id { get; set; }
    public NotificationType Type { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public int? ReportId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public bool IsRead { get; set; }
}

public class NotificationSummaryDto
{
    public int UnreadCount { get; set; }
    public int MaxId { get; set; }
    public List<NotificationItemDto> Items { get; set; } = new();
}
