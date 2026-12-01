using CineBook.Api.Data;
using CineBook.Services.Mock;
using Microsoft.EntityFrameworkCore;

namespace CineBook.Api.Services;

public sealed class CatalogService(CineBookDbContext db)
{
    private static readonly IReadOnlyDictionary<string, Models.Movie> DemoMovieDetails =
        MockData.Movies.ToDictionary(movie => movie.Id);

    public async Task<IEnumerable<object>> MoviesAsync(CancellationToken ct) =>
        (await db.Movies.AsNoTracking().ToListAsync(ct)).Select(MapMovie);

    public Task<List<Brand>> BrandsAsync(CancellationToken ct) =>
        db.Brands.AsNoTracking().ToListAsync(ct);

    public Task<List<Cinema>> CinemasAsync(CancellationToken ct) =>
        db.Cinemas.AsNoTracking().Include(c => c.Brand).ToListAsync(ct);

    public async Task<IEnumerable<object>> MoviesAtCinemaAsync(string id, CancellationToken ct)
    {
        if (!await db.Cinemas.AnyAsync(c => c.Id == id, ct))
            throw new ServiceException(404, "Không tìm thấy rạp.");
        var now = DateTime.UtcNow;
        return (await db.Movies.AsNoTracking().Where(movie => movie.Status == "NowShowing" && db.Showtimes.Any(s =>
            s.MovieId == movie.Id && s.Auditorium!.CinemaId == id && s.EndTimeUtc > now))
            .OrderBy(movie => movie.Title).ToListAsync(ct)).Select(MapMovie);
    }

    public async Task<IEnumerable<object>> ShowtimesAsync(string? movieId, string? cinemaId, DateTime? date, bool upcoming, CancellationToken ct)
    {
        var query = db.Showtimes.AsNoTracking().Include(s => s.Auditorium).AsQueryable();
        if (!string.IsNullOrWhiteSpace(movieId)) query = query.Where(s => s.MovieId == movieId);
        if (!string.IsNullOrWhiteSpace(cinemaId)) query = query.Where(s => s.Auditorium!.CinemaId == cinemaId);
        if (upcoming)
        {
            var now = DateTime.UtcNow;
            query = query.Where(s => s.StartTimeUtc > now);
        }
        if (date is { } day)
        {
            var start = DateTime.SpecifyKind(day.Date.AddHours(-7), DateTimeKind.Utc);
            var end = start.AddDays(1);
            query = query.Where(s => s.StartTimeUtc >= start && s.StartTimeUtc < end);
        }
        return (await query.OrderBy(s => s.StartTimeUtc).ToListAsync(ct)).Select(Map);
    }

    public async Task<object> ShowtimeAsync(string id, CancellationToken ct) =>
        Map(await db.Showtimes.AsNoTracking().Include(s => s.Auditorium).SingleOrDefaultAsync(s => s.Id == id, ct)
            ?? throw new ServiceException(404, "Suất chiếu không tồn tại."));

    private static object MapMovie(Movie movie)
    {
        // The database schema predates these display fields for the bundled demo films.
        var details = DemoMovieDetails.GetValueOrDefault(movie.Id);
        return new
        {
            movie.Id, movie.Title, movie.OriginalTitle, movie.PosterUrl, movie.BackdropUrl,
            TrailerUrl = string.IsNullOrWhiteSpace(movie.TrailerUrl) ? details?.TrailerUrl ?? "" : movie.TrailerUrl,
            movie.DurationMinutes, movie.AgeRating, movie.ReleaseDate, movie.Rating, movie.Status, movie.IsHot,
            movie.Description, movie.Director, Genres = details?.Genres ?? [], Cast = details?.Cast ?? [],
            PlaceholderColorHex = details?.PlaceholderColorHex ?? "#800020"
        };
    }

    private static object Map(Showtime showtime) => new
    {
        showtime.Id, showtime.MovieId, CinemaId = showtime.Auditorium?.CinemaId ?? "",
        showtime.AuditoriumId, AuditoriumName = showtime.Auditorium?.Name ?? "",
        StartTime = new DateTimeOffset(DateTime.SpecifyKind(showtime.StartTimeUtc, DateTimeKind.Utc)).ToOffset(TimeSpan.FromHours(7)),
        showtime.Format, showtime.Language, showtime.BasePrice
    };
}
