using System.Threading.Tasks;
using CineBook.Api.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Linq;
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
    public async Task<IActionResult> GetAll([FromQuery] string? q)
    {
        var movies = _db.Movies.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(q))
        {
            var keyword = q.Trim();

            movies = movies.Where(movie =>
                movie.Title.Contains(keyword) ||
                movie.OriginalTitle.Contains(keyword));
        }

        return Ok(await movies.ToListAsync());
    }
}
