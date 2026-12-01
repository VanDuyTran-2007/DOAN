using CineBook.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace CineBook.Api.Controllers;

[ApiController]
[Route("api")]
public sealed class CinemasController(CatalogService catalog) : ControllerBase
{
    [HttpGet("brands")]
    public async Task<IActionResult> GetBrands(CancellationToken ct) => Ok(await catalog.BrandsAsync(ct));

    [HttpGet("cinemas")]
    public async Task<IActionResult> GetCinemas(CancellationToken ct) => Ok(await catalog.CinemasAsync(ct));

    [HttpGet("cinemas/{id}/movies")]
    public async Task<IActionResult> GetMoviesAtCinema(string id, CancellationToken ct) => Ok(await catalog.MoviesAtCinemaAsync(id, ct));
}
