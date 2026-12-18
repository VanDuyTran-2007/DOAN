using System.Net;
using System.Text.Json;
using CineBook.Models;
using CineBook.Services.Interfaces;

namespace CineBook.Services;

public sealed class SupabaseReservationService(
    SupabaseTransport supabase,
    string checkoutPageUrl = "https://vanduytran-2007.github.io/DOAN/CINEMA_CENTER/docs/demo-checkout.html") : ISeatService, IBookingService
{
    private sealed record CheckoutTokenResponse(string Token, DateTimeOffset ExpiresAt, decimal TotalAmount, string Code);
    public Task<SeatMap> GetSeatMapAsync(string id, CancellationToken ct = default) =>
        supabase.RpcAsync<SeatMap>("cinebook_seat_map", new { p_showtime_id = id }, ct);

    public Task<SeatHold> HoldSeatsAsync(string id, IReadOnlyList<string> seatIds, CancellationToken ct = default) =>
        supabase.RpcAsync<SeatHold>("cinebook_hold_seats", new
        {
            p_session_token = RequireToken(),
            p_showtime_id = id,
            p_seat_ids = seatIds
        }, ct);

    public async Task ReleaseSeatsAsync(string holdId, CancellationToken ct = default)
    {
        var token = supabase.SessionToken;
        if (string.IsNullOrWhiteSpace(token)) return;
        await supabase.RpcAsync<JsonElement>("cinebook_release_hold",
            new { p_session_token = token, p_hold_id = holdId }, ct);
    }

    public async Task<IReadOnlyList<Combo>> GetCombosAsync(CancellationToken ct = default) =>
        await supabase.RpcAsync<Combo[]>("cinebook_combos", new { }, ct);

    public Task<Booking> CreateBookingAsync(CreateBookingRequest request, CancellationToken ct = default) =>
        supabase.RpcAsync<Booking>("cinebook_create_booking", new
        {
            p_session_token = RequireToken(),
            p_showtime_id = request.ShowtimeId,
            p_hold_id = request.HoldId,
            p_seat_ids = request.SeatIds,
            p_combos = request.Combos
        }, ct);

    public Task<Booking> GetBookingAsync(string id, CancellationToken ct = default) =>
        supabase.RpcAsync<Booking>("cinebook_get_booking",
            new { p_session_token = RequireToken(), p_booking_id = id }, ct);

    public async Task<DemoCheckoutLink> CreateDemoCheckoutAsync(string id, CancellationToken ct = default)
    {
        var res = await supabase.RpcAsync<CheckoutTokenResponse>("cinebook_create_checkout_token",
            new { p_session_token = RequireToken(), p_booking_id = id }, ct);
        return new DemoCheckoutLink(
            $"{checkoutPageUrl}?token={Uri.EscapeDataString(res.Token)}",
            res.ExpiresAt,
            res.TotalAmount,
            res.Code);
    }

    public Task<PaymentResult> ConfirmPaymentAsync(string id, PaymentMethod method, CancellationToken ct = default) =>
        supabase.RpcAsync<PaymentResult>("cinebook_confirm_payment", new
        {
            p_session_token = RequireToken(),
            p_booking_id = id,
            p_method = method.ToString()
        }, ct);

    public async Task<IReadOnlyList<Booking>> GetMyTicketsAsync(CancellationToken ct = default) =>
        await supabase.RpcAsync<Booking[]>("cinebook_my_tickets",
            new { p_session_token = RequireToken() }, ct);

    private string RequireToken() =>
        supabase.SessionToken ?? throw new CineBookApiException(HttpStatusCode.Unauthorized, "Bạn cần đăng nhập để đặt vé.");
}
