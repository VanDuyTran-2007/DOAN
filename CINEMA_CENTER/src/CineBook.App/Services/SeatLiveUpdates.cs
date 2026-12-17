using Microsoft.AspNetCore.SignalR.Client;

namespace CineBook.Services;

public sealed class SeatLiveUpdates(ApiTransport? api = null)
{
    internal async Task WatchAsync(string showtimeId, Func<Task> refresh, CancellationToken ct)
    {
        if (api is null) return;
        var address = new Uri(api.Http.BaseAddress!, "hubs/seats");
        await using var connection = new HubConnectionBuilder().WithUrl(address).WithAutomaticReconnect().Build();
        using var subscription = connection.On("SeatsChanged", refresh);
        connection.Reconnected += async _ =>
        {
            if (ct.IsCancellationRequested) return;
            await connection.InvokeAsync("Watch", showtimeId, ct);
            await refresh();
        };

        await connection.StartAsync(ct);
        await connection.InvokeAsync("Watch", showtimeId, ct);
        await refresh();
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
    }
}
