using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CineBook.Api.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CineBook.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class MoviesController : ControllerBase
{
    private readonly CineBookDbContext _db;

    public MoviesController(CineBookDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var movies = await _db.Movies.AsNoTracking().ToListAsync();
        await AttachGenresAndCastAsync(movies);
        return Ok(movies);
    }

    [HttpGet("now-showing")]
    public async Task<IActionResult> GetNowShowing()
    {
        var movies = await _db.Movies.AsNoTracking()
            .Where(m => m.Status == "NowShowing")
            .ToListAsync();
        await AttachGenresAndCastAsync(movies);
        return Ok(movies);
    }

    [HttpGet("coming-soon")]
    public async Task<IActionResult> GetComingSoon()
    {
        var movies = await _db.Movies.AsNoTracking()
            .Where(m => m.Status == "ComingSoon")
            .ToListAsync();
        await AttachGenresAndCastAsync(movies);
        return Ok(movies);
    }

    [HttpGet("hot")]
    public async Task<IActionResult> GetHot()
    {
        var movies = await _db.Movies.AsNoTracking()
            .Where(m => m.IsHot)
            .ToListAsync();
        await AttachGenresAndCastAsync(movies);
        return Ok(movies);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(string id)
    {
        var movie = await _db.Movies.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id);
        if (movie is null) return NotFound();

        await AttachGenresAndCastAsync([movie]);
        return Ok(movie);
    }

    private async Task AttachGenresAndCastAsync(List<Movie> movies)
    {
        if (movies.Count == 0) return;
        var ids = movies.Select(m => m.Id).ToList();

        var genresMap = (await _db.MovieGenres.AsNoTracking()
                .Where(g => ids.Contains(g.MovieId))
                .ToListAsync())
            .GroupBy(g => g.MovieId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Genre).ToList());

        var castMap = (await _db.MovieCast.AsNoTracking()
                .Where(c => ids.Contains(c.MovieId))
                .OrderBy(c => c.SortOrder)
                .ToListAsync())
            .GroupBy(c => c.MovieId)
            .ToDictionary(c => c.Key, c => c.Select(x => x.ActorName).ToList());

        foreach (var m in movies)
        {
            if (genresMap.TryGetValue(m.Id, out var g)) m.Genres = g;
            if (castMap.TryGetValue(m.Id, out var c)) m.Cast = c;
        }
    }
}