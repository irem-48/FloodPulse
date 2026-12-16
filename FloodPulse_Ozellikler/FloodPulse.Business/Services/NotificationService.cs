using FloodPulse.Business.Interfaces;
using FloodPulse.DataAccess.Context;
using FloodPulse.Entities.DTOs;
using FloodPulse.Entities.Models;
using Microsoft.EntityFrameworkCore;

namespace FloodPulse.Business.Services;

public class NotificationService : INotificationService
{
    /// <summary>Daha eski bildirimler "okunmamış" sayılmaz (yeni eklenen yetkiliye eski yığın düşmesin).</summary>
    public static readonly TimeSpan UnreadWindow = TimeSpan.FromDays(7);

    private readonly ApplicationDbContext _db;

    public NotificationService(ApplicationDbContext db) => _db = db;

    public async Task<NotificationSummaryDto> GetSummaryAsync(string userId, int take = 15, CancellationToken ct = default)
    {
        var since = DateTime.UtcNow - UnreadWindow;

        var unread = await _db.Notifications.AsNoTracking()
            .Where(n => n.CreatedAt >= since &&
                        !_db.NotificationReads.Any(r => r.NotificationId == n.Id && r.UserId == userId))
            .CountAsync(ct);

        var items = await _db.Notifications.AsNoTracking()
            .Where(n => n.CreatedAt >= since)
            .OrderByDescending(n => n.Id)
            .Take(Math.Clamp(take, 1, 50))
            .Select(n => new NotificationItemDto
            {
                Id = n.Id,
                Type = n.Type,
                Title = n.Title,
                Message = n.Message,
                ReportId = n.ReportId,
                CreatedAtUtc = n.CreatedAt,
                IsRead = _db.NotificationReads.Any(r => r.NotificationId == n.Id && r.UserId == userId)
            })
            .ToListAsync(ct);

        return new NotificationSummaryDto
        {
            UnreadCount = unread,
            Items = items,
            MaxId = items.Count > 0 ? items[0].Id : 0
        };
    }

    public async Task MarkReadAsync(string userId, int notificationId, CancellationToken ct = default)
    {
        var exists = await _db.Notifications.AnyAsync(n => n.Id == notificationId, ct);
        if (!exists) return;

        var already = await _db.NotificationReads.AnyAsync(r => r.NotificationId == notificationId && r.UserId == userId, ct);
        if (already) return;

        _db.NotificationReads.Add(new NotificationRead { NotificationId = notificationId, UserId = userId, ReadAt = DateTime.UtcNow });
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Eşzamanlı istek aynı kaydı yazmış olabilir (bileşik anahtar); zararsız.
            _db.ChangeTracker.Clear();
        }
    }

    public async Task MarkAllReadAsync(string userId, CancellationToken ct = default)
    {
        var since = DateTime.UtcNow - UnreadWindow;

        var unreadIds = await _db.Notifications.AsNoTracking()
            .Where(n => n.CreatedAt >= since &&
                        !_db.NotificationReads.Any(r => r.NotificationId == n.Id && r.UserId == userId))
            .Select(n => n.Id)
            .ToListAsync(ct);

        if (unreadIds.Count == 0) return;

        var now = DateTime.UtcNow;
        foreach (var id in unreadIds)
            _db.NotificationReads.Add(new NotificationRead { NotificationId = id, UserId = userId, ReadAt = now });

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            _db.ChangeTracker.Clear();
        }
    }
}
