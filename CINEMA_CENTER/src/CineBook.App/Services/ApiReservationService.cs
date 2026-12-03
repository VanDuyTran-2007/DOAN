using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using CineBook.Models;
using CineBook.Services.Interfaces;

namespace CineBook.Services;

public sealed class ApiReservationService(ApiTransport api) : ISeatService, IBookingService
{
    public Task<SeatMap> GetSeatMapAsync(string id, CancellationToken ct = default) =>
        api.GetAsync<SeatMap>($"api/showtimes/{Uri.EscapeDataString(id)}/seats", ct);

    public Task<SeatHold> HoldSeatsAsync(string id, IReadOnlyList<string> seatIds, CancellationToken ct = default) =>
        PostAsync<SeatHold>($"api/showtimes/{Uri.EscapeDataString(id)}/holds", new { seatIds }, ct);

    public async Task ReleaseSeatsAsync(string holdId, CancellationToken ct = default)
    {
        using var response = await api.Http.DeleteAsync($"api/holds/{Uri.EscapeDataString(holdId)}", ct);
        await api.CheckAsync(response, ct);
    }

    public async Task<IReadOnlyList<Combo>> GetCombosAsync(CancellationToken ct = default) =>
        await api.GetAsync<Combo[]>("api/combos", ct);

    public async Task<Booking> CreateBookingAsync(CreateBookingRequest request, CancellationToken ct = default)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "api/bookings") { Content = JsonContent.Create(request) };
        message.Headers.Add("Idempotency-Key", request.HoldId);
        using var response = await api.Http.SendAsync(message, ct);
        await api.CheckAsync(response, ct);
        return await ApiTransport.ReadAsync<Booking>(response, ct);
    }

    public Task<PaymentResult> ConfirmPaymentAsync(string id, PaymentMethod method, CancellationToken ct = default) =>
        PostAsync<PaymentResult>($"api/bookings/{Uri.EscapeDataString(id)}/pay", new { method = method.ToString() }, ct);

    public Task<Booking> GetBookingAsync(string id, CancellationToken ct = default) =>
        api.GetAsync<Booking>($"api/bookings/{Uri.EscapeDataString(id)}", ct);

    public async Task<DemoCheckoutLink> CreateDemoCheckoutAsync(string id, CancellationToken ct = default)
    {
        using var response = await api.Http.PostAsync($"api/bookings/{Uri.EscapeDataString(id)}/demo-checkout", null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound &&
            response.Content.Headers.ContentType?.MediaType != "application/problem+json")
            throw new CineBookApiException(HttpStatusCode.NotFound,
                "Máy chủ API chưa có chức năng thanh toán QR. Hãy cập nhật bản triển khai CineBook.Api rồi thử lại.");
        await api.CheckAsync(response, ct);
        var checkout = await ApiTransport.ReadAsync<DemoCheckoutLink>(response, ct);
        var origin = api.Http.BaseAddress!;
        if (!checkout.Path.StartsWith("/demo-checkout/", StringComparison.Ordinal) ||
            !Uri.TryCreate(origin, checkout.Path, out var address) || address.GetLeftPart(UriPartial.Authority) != origin.GetLeftPart(UriPartial.Authority))
            throw new InvalidOperationException("Máy chủ trả về liên kết thanh toán không hợp lệ.");
        return checkout with { Path = address.AbsoluteUri };
    }

    public async Task<IReadOnlyList<Booking>> GetMyTicketsAsync(CancellationToken ct = default) =>
        await api.GetAsync<Booking[]>("api/me/bookings", ct);

    private async Task<T> PostAsync<T>(string path, object request, CancellationToken ct)
    {
        using var response = await api.Http.PostAsJsonAsync(path, request, ct);
        await api.CheckAsync(response, ct);
        return await ApiTransport.ReadAsync<T>(response, ct);
    }
}
