using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using CineBook.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace CineBook.Api.Controllers;

[ApiController]
[Authorize]
[Route("api")]
public sealed class BookingsController(ReservationService reservations, IConfiguration configuration) : ControllerBase
{
    [AllowAnonymous]
    [HttpGet("combos")]
    public async Task<IActionResult> GetCombos(CancellationToken ct) => Ok(await reservations.GetCombosAsync(ct));

    [HttpPost("bookings")]
    public async Task<IActionResult> CreateBooking(CreateBookingDto request,
        [FromHeader(Name = "Idempotency-Key")] string? requestKey, CancellationToken ct) =>
        Ok(await reservations.CreateAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, request.ShowtimeId,
            request.HoldId, request.SeatIds, request.Combos ?? [], requestKey, ct));

    [HttpGet("bookings/{bookingId}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> GetBooking(string bookingId, CancellationToken ct) =>
        Ok(await reservations.GetBookingAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, bookingId, ct));

    [HttpPost("bookings/{bookingId}/demo-checkout")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> CreateDemoCheckout(string bookingId, [FromServices] DemoCheckoutLinks links, CancellationToken ct)
    {
        if (!configuration.GetValue<bool>("CineBook:EnableDemoPayments"))
            return Problem(statusCode: 503, detail: "Thanh toán mô phỏng chưa được bật trên máy chủ.");
        var owner = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var invoice = await reservations.GetDemoInvoiceAsync(owner, bookingId, ct);
        if (invoice.Status != "Pending")
            return Problem(statusCode: 409, detail: "Đơn này không còn chờ thanh toán.");
        return Ok(new { Path = links.Create(owner, bookingId, invoice.ExpiresAt), invoice.ExpiresAt, invoice.TotalAmount, invoice.Code });
    }

    [HttpPost("bookings/{bookingId}/pay")]
    public async Task<IActionResult> ConfirmPayment(string bookingId, ConfirmPaymentDto request, CancellationToken ct)
    {
        if (!configuration.GetValue<bool>("CineBook:EnableDemoPayments"))
            return Problem(statusCode: 503, detail: "Thanh toán mô phỏng chưa được bật trên máy chủ.");
        var booking = await reservations.PayDemoAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, bookingId, request.Method, ct);
        return Ok(new { Success = true, Booking = booking });
    }

    [HttpGet("me/bookings")]
    public async Task<IActionResult> GetMyTickets(CancellationToken ct) =>
        Ok(await reservations.GetTicketsAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct));
}
