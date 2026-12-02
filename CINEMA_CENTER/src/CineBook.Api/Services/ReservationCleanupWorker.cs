using CineBook.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace CineBook.Api.Services;

internal sealed class ReservationCleanupWorker(IServiceScopeFactory scopes, SeatUpdates updates,
    ILogger<ReservationCleanupWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CineBookDbContext>();
                var now = DateTime.UtcNow;
                var showtimes = await db.SeatHolds.Where(h => h.ExpiresAtUtc <= now)
                    .Select(h => h.ShowtimeId).Distinct().OrderBy(id => id).Take(50).ToListAsync(stoppingToken);
                if (showtimes.Count > 0)
                {
                    // Only expired holds are removed. No reservation writer can extend these rows.
                    await db.SeatHolds.Where(h => h.ExpiresAtUtc <= now && showtimes.Contains(h.ShowtimeId))
                        .ExecuteDeleteAsync(stoppingToken);
                    await Task.WhenAll(showtimes.Select(updates.NotifyAsync));
                }
                await db.Bookings.Where(b => b.Status == "Pending" && b.ExpiresAtUtc <= now)
                    .ExecuteUpdateAsync(set => set.SetProperty(b => b.Status, "Expired"), stoppingToken);
                await db.DesktopSessions.Where(s => s.ExpiresAtUtc <= now).ExecuteDeleteAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Không dọn được lượt giữ ghế hết hạn.");
            }
        }
    }
}
