using CineBook.Services.Mock;
using Microsoft.EntityFrameworkCore;

namespace CineBook.Api.Data;

internal sealed class DemoScheduleWorker(IServiceScopeFactory scopes, ILogger<DemoScheduleWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var interval = TimeSpan.FromMinutes(5);
            try
            {
                await ExtendScheduleIfExpiredAsync(stoppingToken);
                interval = TimeSpan.FromMinutes(30);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Không cập nhật được lịch chiếu demo. Sẽ thử lại.");
            }
            await Task.Delay(interval, stoppingToken);
        }
    }

    private async Task ExtendScheduleIfExpiredAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CineBookDbContext>();
        if (!await db.Database.CanConnectAsync(ct) || (await db.Database.GetPendingMigrationsAsync(ct)).Any())
            return;

        var today = DemoDataSeeder.CinemaToday();
        var monday = DemoDataSeeder.WeekMonday(today);
        var nextSundayUtc = new DateTimeOffset(monday.AddDays(13).ToDateTime(TimeOnly.MinValue), MockData.VnOffset).UtcDateTime;
        var nowShowingIds = await db.Movies.AsNoTracking()
            .Where(m => m.Status == "NowShowing")
            .Select(m => m.Id)
            .ToListAsync(ct);
        if (nowShowingIds.Count == 0) return;

        var coveredCount = await db.Showtimes.AsNoTracking()
            .Where(s => s.StartTimeUtc >= nextSundayUtc && nowShowingIds.Contains(s.MovieId))
            .Select(s => s.MovieId)
            .Distinct()
            .CountAsync(ct);
        if (coveredCount >= nowShowingIds.Count) return;

        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var added = await DemoDataSeeder.AddShowtimesAsync(db, today, ct);
        if (added > 0)
        {
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Đã bổ sung {Count} suất chiếu lặp lại T2-CN từ tuần {Monday}.", added, monday);
        }
        await transaction.CommitAsync(ct);
    }
}
