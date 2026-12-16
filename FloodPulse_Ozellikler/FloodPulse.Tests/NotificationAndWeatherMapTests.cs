using FloodPulse.Business.Configuration;
using FloodPulse.Business.External;
using FloodPulse.Business.Services;
using FloodPulse.Entities.Enums;
using FloodPulse.Entities.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FloodPulse.Tests;

public class NotificationServiceTests
{
    private static async Task<int[]> AddNotificationsAsync(TestDb t, int count, DateTime? createdAt = null)
    {
        for (var i = 0; i < count; i++)
        {
            t.Db.Notifications.Add(new Notification
            {
                Type = NotificationType.NewReport,
                Title = "Yeni bildirim",
                Message = $"Test {i}",
                CreatedAt = createdAt ?? DateTime.UtcNow.AddMinutes(-i)
            });
        }
        await t.Db.SaveChangesAsync();
        return await t.Db.Notifications.OrderBy(n => n.Id).Select(n => n.Id).ToArrayAsync();
    }

    [Fact]
    public async Task UnreadCount_IsTrackedPerUser()
    {
        using var t = new TestDb();
        var ids = await AddNotificationsAsync(t, 3);
        var svc = new NotificationService(t.Db);

        await svc.MarkReadAsync("userA", ids[0]);

        Assert.Equal(2, (await svc.GetSummaryAsync("userA")).UnreadCount);
        Assert.Equal(3, (await svc.GetSummaryAsync("userB")).UnreadCount);   // başkasının okuması etkilemez
    }

    [Fact]
    public async Task MarkRead_IsIdempotent()
    {
        using var t = new TestDb();
        var ids = await AddNotificationsAsync(t, 1);
        var svc = new NotificationService(t.Db);

        await svc.MarkReadAsync("userA", ids[0]);
        await svc.MarkReadAsync("userA", ids[0]);   // ikinci kez hata vermemeli

        Assert.Equal(1, await t.Db.NotificationReads.CountAsync());
    }

    [Fact]
    public async Task MarkAllRead_OnlyAffectsThatUser()
    {
        using var t = new TestDb();
        await AddNotificationsAsync(t, 4);
        var svc = new NotificationService(t.Db);

        await svc.MarkAllReadAsync("userA");

        Assert.Equal(0, (await svc.GetSummaryAsync("userA")).UnreadCount);
        Assert.Equal(4, (await svc.GetSummaryAsync("userB")).UnreadCount);
    }

    [Fact]
    public async Task OldNotifications_AreNotCountedAsUnread()
    {
        using var t = new TestDb();
        await AddNotificationsAsync(t, 2, createdAt: DateTime.UtcNow.AddDays(-10));
        var svc = new NotificationService(t.Db);

        var summary = await svc.GetSummaryAsync("userA");

        Assert.Equal(0, summary.UnreadCount);
        Assert.Empty(summary.Items);
    }

    [Fact]
    public async Task Summary_ReturnsNewestFirst_AndMaxId()
    {
        using var t = new TestDb();
        var ids = await AddNotificationsAsync(t, 3);
        var svc = new NotificationService(t.Db);

        var summary = await svc.GetSummaryAsync("userA");

        Assert.Equal(ids.Max(), summary.MaxId);
        Assert.Equal(ids.Max(), summary.Items[0].Id);
    }
}

public class PrecipitationGridTests
{
    [Fact]
    public void BuildGrid_CoversPilotBounds_WithAlignedCells()
    {
        var zones = new PilotRegion(Microsoft.Extensions.Options.Options.Create(new PilotRegionOptions())).Zones;

        var grid = PrecipitationMapService.BuildGrid(zones, 0.2);

        Assert.InRange(grid.Count, 60, 160);
        Assert.All(grid, p =>
        {
            Assert.InRange(p.Lat, 36.3, 37.8);
            Assert.InRange(p.Lng, 26.9, 30.0);
            Assert.Equal(0, Math.Round(p.Lat / 0.2) * 0.2 - p.Lat, 3);   // adım katlarına hizalı
        });
        Assert.Equal(grid.Count, grid.Distinct().Count());               // tekrar yok
    }

    [Fact]
    public void BuildGrid_EmptyZonesOrBadStep_ReturnsEmpty()
    {
        Assert.Empty(PrecipitationMapService.BuildGrid(Array.Empty<PilotZone>(), 0.2));
        Assert.Empty(PrecipitationMapService.BuildGrid(new[] { new PilotZone { MinLatitude = 1, MaxLatitude = 2, MinLongitude = 1, MaxLongitude = 2 } }, 0));
    }

    [Fact]
    public void ParseResponse_MultiLocation_ReadsSeriesInOrder_AndKeepsNulls()
    {
        const string json = """
            [
              {"latitude":36.4,"longitude":27.2,"hourly":{"time":["2026-11-19T00:00","2026-11-19T01:00"],"precipitation":[0.0,1.2]}},
              {"latitude":36.4,"longitude":27.4,"hourly":{"time":["2026-11-19T00:00","2026-11-19T01:00"],"precipitation":[null,0.4]}}
            ]
            """;

        var r = OpenMeteoGridClient.ParseResponse(json, expectedPoints: 2);

        Assert.True(r.Success);
        Assert.Equal(2, r.Times.Count);
        Assert.Equal(DateTimeKind.Utc, r.Times[0].Kind);
        Assert.Equal(2, r.Series.Count);
        Assert.Equal(1.2, r.Series[0].Values[1]);
        Assert.Null(r.Series[1].Values[0]);          // null kalır, 0'a çevrilmez
    }

    [Fact]
    public void ParseResponse_SingleObject_IsAcceptedAsOnePoint()
    {
        const string json = """{"hourly":{"time":["2026-11-19T00:00"],"precipitation":[0.3]}}""";

        var r = OpenMeteoGridClient.ParseResponse(json, expectedPoints: 1);

        Assert.True(r.Success);
        Assert.Single(r.Series);
    }

    [Fact]
    public void ParseResponse_WrongPointCountOrError_Fails()
    {
        const string one = """{"hourly":{"time":["2026-11-19T00:00"],"precipitation":[0.3]}}""";
        Assert.False(OpenMeteoGridClient.ParseResponse(one, expectedPoints: 5).Success);
        Assert.False(OpenMeteoGridClient.ParseResponse("""{"error":true,"reason":"limit"}""", 1).Success);
        Assert.False(OpenMeteoGridClient.ParseResponse("<html>", 1).Success);
    }
}
