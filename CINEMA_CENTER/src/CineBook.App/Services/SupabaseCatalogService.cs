using System.Globalization;
using System.Net;
using CineBook.Models;
using CineBook.Services.Interfaces;

namespace CineBook.Services;

public sealed class SupabaseCatalogService(SupabaseTransport supabase) : IMovieService, ICinemaService, IShowtimeService
{
    private static readonly TimeSpan CatalogCacheTtl = TimeSpan.FromMinutes(2);
    private readonly CachedSlot<Movie[]> moviesCache = new();
    private readonly CachedSlot<Brand[]> brandsCache = new();
    private readonly CachedSlot<Cinema[]> cinemasCache = new();

    private sealed class CachedSlot<T>
    {
        private readonly object gate = new();
        private Task<T>? task;
        private DateTimeOffset expiresAt;

        internal Task<T> GetAsync(Func<Task<T>> loader, CancellationToken ct)
        {
            lock (gate)
            {
                if (task is null || task.IsFaulted || (task.IsCompletedSuccessfully && DateTimeOffset.UtcNow >= expiresAt))
                {
                    expiresAt = DateTimeOffset.UtcNow + CatalogCacheTtl;
                    task = loader();
                    _ = task.ContinueWith(static failed => { _ = failed.Exception; },
                        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
                return task.WaitAsync(ct);
            }
        }
    }

    private Task<Movie[]> MoviesAsync(CancellationToken ct) =>
        moviesCache.GetAsync(() => supabase.RpcAsync<Movie[]>("cinebook_movies", new { }, CancellationToken.None), ct);

    public async Task<IReadOnlyList<Movie>> GetNowShowingAsync(CancellationToken ct = default) =>
        (await MoviesAsync(ct)).Where(m => m.Status == MovieStatus.NowShowing).ToArray();

    public async Task<IReadOnlyList<Movie>> GetComingSoonAsync(CancellationToken ct = default) =>
        (await MoviesAsync(ct)).Where(m => m.Status == MovieStatus.ComingSoon).ToArray();

    public async Task<IReadOnlyList<Movie>> GetHotAsync(CancellationToken ct = default) =>
        (await MoviesAsync(ct)).Where(m => m.IsHot).ToArray();

    public async Task<Movie?> GetByIdAsync(string id, CancellationToken ct = default) =>
        (await MoviesAsync(ct)).FirstOrDefault(m => m.Id == id);

    public async Task<IReadOnlyList<Movie>> SearchAsync(string keyword, CancellationToken ct = default) =>
        (await MoviesAsync(ct)).Where(m => m.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
            m.OriginalTitle.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToArray();

    public async Task<PagedResult<Movie>> GetByGenreAsync(MovieQuery query, CancellationToken ct = default)
    {
        IEnumerable<Movie> movies = await MoviesAsync(ct);
        if (!string.IsNullOrEmpty(query.Genre)) movies = movies.Where(m => m.Genres.Contains(query.Genre));
        if (query.Status is { } status) movies = movies.Where(m => m.Status == status);
        if (query.Format is { } format)
        {
            var movieIds = (await supabase.RpcAsync<string[]>("cinebook_movie_ids_by_format",
                new { p_format = format.ToString() }, ct)).ToHashSet(StringComparer.Ordinal);
            movies = movies.Where(m => movieIds.Contains(m.Id));
        }
        var matching = (query.Sort == MovieSort.Rating ? movies.OrderByDescending(m => m.Rating) :
            movies.OrderByDescending(m => m.ReleaseDate)).ToArray();
        return new(matching.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToArray(),
            matching.Length, query.Page, query.PageSize);
    }

    public async Task<IReadOnlyList<string>> GetGenresAsync(CancellationToken ct = default) =>
        (await MoviesAsync(ct)).SelectMany(m => m.Genres).Distinct().Order().ToArray();

    public async Task<IReadOnlyList<Brand>> GetBrandsAsync(CancellationToken ct = default) =>
        await brandsCache.GetAsync(() => supabase.RpcAsync<Brand[]>("cinebook_brands", new { }, CancellationToken.None), ct);

    public async Task<IReadOnlyList<Cinema>> GetCinemasAsync(CinemaFilter filter, CancellationToken ct = default) =>
        (await cinemasCache.GetAsync(() => supabase.RpcAsync<Cinema[]>("cinebook_cinemas", new { }, CancellationToken.None), ct)).Where(c =>
            (filter.BrandId is null || c.BrandId == filter.BrandId) &&
            (filter.City is null || c.City == filter.City) &&
            (filter.District is null || c.District == filter.District)).ToArray();

    public async Task<IReadOnlyList<Cinema>> GetNearbyAsync(double lat, double lng, double radiusKm, CancellationToken ct = default) =>
        await supabase.RpcAsync<Cinema[]>("cinebook_nearby_cinemas",
            new { p_lat = lat, p_lng = lng, p_radius_km = radiusKm }, ct);

    public async Task<IReadOnlyList<Movie>> GetMoviesAtCinemaAsync(string id, CancellationToken ct = default) =>
        await supabase.RpcAsync<Movie[]>("cinebook_movies_at_cinema", new { p_cinema_id = id }, ct);

    public async Task<IReadOnlyList<Showtime>> GetShowtimesAsync(string movieId, string? cinemaId, DateTime date, CancellationToken ct = default) =>
        await supabase.RpcAsync<Showtime[]>("cinebook_showtimes", new
        {
            p_movie_id = movieId,
            p_cinema_id = string.IsNullOrWhiteSpace(cinemaId) ? null : cinemaId,
            p_date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            p_upcoming = true
        }, ct);

    async Task<Showtime?> IShowtimeService.GetByIdAsync(string id, CancellationToken ct)
    {
        try
        {
            return await supabase.RpcAsync<Showtime?>("cinebook_showtime", new { p_showtime_id = id }, ct);
        }
        catch (CineBookApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}
