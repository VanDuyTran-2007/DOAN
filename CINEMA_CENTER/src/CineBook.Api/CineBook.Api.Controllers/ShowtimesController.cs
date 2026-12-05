using CineBook.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace CineBook.Api.Controllers;

[ApiController]
[Route("api/showtimes")]
public sealed class ShowtimesController(CatalogService catalog) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetShowtimes([FromQuery] string? movieId, [FromQuery] string? cinemaId,
        [FromQuery] DateTime? date, [FromQuery] bool upcoming, CancellationToken ct) =>
        Ok(await catalog.ShowtimesAsync(movieId, cinemaId, date, upcoming, ct));

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(string id, CancellationToken ct) => Ok(await catalog.ShowtimeAsync(id, ct));
}
