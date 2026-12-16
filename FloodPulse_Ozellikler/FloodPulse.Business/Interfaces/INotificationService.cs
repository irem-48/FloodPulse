using FloodPulse.Entities.DTOs;

namespace FloodPulse.Business.Interfaces;

public interface INotificationService
{
    Task<NotificationSummaryDto> GetSummaryAsync(string userId, int take = 15, CancellationToken ct = default);
    Task MarkReadAsync(string userId, int notificationId, CancellationToken ct = default);
    Task MarkAllReadAsync(string userId, CancellationToken ct = default);
}
