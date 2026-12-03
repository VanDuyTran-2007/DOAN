using Microsoft.AspNetCore.SignalR;

namespace CineBook.Api.Services;

public sealed class SeatHub : Hub
{
    public Task Watch(string showtimeId) =>
        string.IsNullOrWhiteSpace(showtimeId) || showtimeId.Length > 128
            ? throw new HubException("Mã suất chiếu không hợp lệ.")
            : Groups.AddToGroupAsync(Context.ConnectionId, showtimeId, Context.ConnectionAborted);
}

public sealed class SeatUpdates(IHubContext<SeatHub> hub, ILogger<SeatUpdates> logger)
{
    internal async Task NotifyAsync(string showtimeId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await hub.Clients.Group(showtimeId).SendAsync("SeatsChanged", timeout.Token); }
        catch (Exception ex) { logger.LogWarning(ex, "Không gửi được cập nhật sơ đồ ghế."); }
    }
}
