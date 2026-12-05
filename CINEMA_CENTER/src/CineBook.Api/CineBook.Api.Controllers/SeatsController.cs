using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using CineBook.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace CineBook.Api.Controllers;

[ApiController]
[Authorize]
[Route("api")]
public sealed class SeatsController(ReservationService reservations) : ControllerBase
{
    [AllowAnonymous]
    [HttpGet("showtimes/{showtimeId}/seats")]
    public async Task<IActionResult> GetSeatMap(string showtimeId, CancellationToken ct) =>
        Ok(await reservations.GetSeatMapAsync(showtimeId, ct));

    [HttpPost("showtimes/{showtimeId}/holds")]
    public async Task<IActionResult> HoldSeats(string showtimeId, HoldSeatsRequest request, CancellationToken ct) =>
        Ok(await reservations.HoldAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, showtimeId, request.SeatIds, ct));

    [HttpDelete("holds/{holdId}")]
    public async Task<IActionResult> ReleaseHold(string holdId, CancellationToken ct)
    {
        await reservations.ReleaseAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, holdId, ct);
        return NoContent();
    }
}
