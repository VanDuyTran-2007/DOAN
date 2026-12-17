using System.Data.Common;
using CineBook.Api.Data;
using CineBook.Services;
using CineBook.Services.Mock;
using Microsoft.EntityFrameworkCore;

namespace CineBook.Api.Services;

public sealed class CatalogService(CineBookDbContext db, TicketPricing pricing)
{
    private static readonly IReadOnlyDictionary<string, Models.Movie> DemoMovieDetails =
        MockData.Movies.ToDictionary(movie => movie.Id);

    public async Task<IEnumerable<object>> MoviesAsync(CancellationToken ct)
    {
        var movies = await db.Movies.AsNoTracking().ToListAsync(ct);
        return await MapMoviesAsync(movies, ct);
    }

    public Task<List<Brand>> BrandsAsync(CancellationToken ct) =>
        db.Brands.AsNoTracking().ToListAsync(ct);

    public Task<List<Cinema>> CinemasAsync(CancellationToken ct) =>
        db.Cinemas.AsNoTracking().Include(c => c.Brand).ToListAsync(ct);

    public async Task<IEnumerable<object>> NearbyAsync(double lat, double lng, double radiusKm, CancellationToken ct)
    {
        if (!double.IsFinite(lat) || !double.IsFinite(lng) || !double.IsFinite(radiusKm) ||
            lat is < -90 or > 90 || lng is < -180 or > 180 || radiusKm is <= 0 or > 200)
            throw new ServiceException(400, "Tọa độ hoặc bán kính tìm rạp không hợp lệ.");

        Dictionary<string, double> distances;
        if (db.Database.IsNpgsql())
        {
            var nearby = await db.Database.SqlQuery<CinemaDistanceRow>($"""
                SELECT c."Id", extensions.ST_Distance(
                    extensions.ST_SetSRID(extensions.ST_MakePoint(c."Longitude", c."Latitude"), 4326)::extensions.geography,
                    extensions.ST_SetSRID(extensions.ST_MakePoint({lng}, {lat}), 4326)::extensions.geography) / 1000 AS "DistanceKm"
                FROM cinebook."Cinemas" c
                WHERE extensions.ST_DWithin(
                    extensions.ST_SetSRID(extensions.ST_MakePoint(c."Longitude", c."Latitude"), 4326)::extensions.geography,
                    extensions.ST_SetSRID(extensions.ST_MakePoint({lng}, {lat}), 4326)::extensions.geography, {radiusKm * 1000})
                """).ToListAsync(ct);
            distances = nearby.ToDictionary(c => c.Id, c => c.DistanceKm);
        }
        else
        {
            var coordinates = await db.Cinemas.Select(c => new { c.Id, c.Latitude, c.Longitude }).ToListAsync(ct);
            distances = coordinates.Select(c => (c.Id, Distance: CinemaDistance.Kilometers(lat, lng, c.Latitude, c.Longitude)))
                .Where(c => c.Distance <= radiusKm).ToDictionary(c => c.Id, c => c.Distance);
        }

        var ids = distances.Keys.ToArray();
        var cinemas = await db.Cinemas.AsNoTracking().Include(c => c.Brand).Where(c => ids.Contains(c.Id)).ToListAsync(ct);
        return cinemas.OrderBy(c => distances[c.Id]).Select(c => new
        {
            c.Id,
            c.BrandId,
            c.Name,
            c.Address,
            c.City,
            c.District,
            c.Latitude,
            c.Longitude,
            c.Brand,
            DistanceKm = distances[c.Id]
        });
    }

    private sealed class CinemaDistanceRow
    {
        public string Id { get; set; } = "";
        public double DistanceKm { get; set; }
    }

    private async Task<IEnumerable<object>> MapMoviesAsync(IReadOnlyList<Movie> movies, CancellationToken ct)
    {
        if (movies.Count == 0) return [];
        var movieIds = movies.Select(m => m.Id).ToArray();
        var genresLookup = await LoadGenresLookupAsync(movieIds, ct);
        var castLookup = await LoadCastLookupAsync(movieIds, ct);
        return movies.Select(m => MapMovie(m, genresLookup, castLookup));
    }

    private async Task<Dictionary<string, string[]>> LoadGenresLookupAsync(string[] movieIds, CancellationToken ct)
    {
        try
        {
            var rows = await db.MovieGenres.AsNoTracking()
                .Where(r => movieIds.Contains(r.MovieId))
                .OrderBy(r => r.Genre)
                .ToListAsync(ct);

            return rows
                .GroupBy(r => r.MovieId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.Genre).ToArray());
        }
        catch (DbException)
        {
            return [];
        }
    }

    private async Task<Dictionary<string, string[]>> LoadCastLookupAsync(string[] movieIds, CancellationToken ct)
    {
        try
        {
            var rows = await db.MovieCast.AsNoTracking()
                .Where(r => movieIds.Contains(r.MovieId))
                .OrderBy(r => r.SortOrder)
                .ThenBy(r => r.ActorName)
                .ToListAsync(ct);

            return rows
                .GroupBy(r => r.MovieId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.ActorName).ToArray());
        }
        catch (DbException)
        {
            return [];
        }
    }

    public async Task<IEnumerable<object>> MoviesAtCinemaAsync(string id, CancellationToken ct)
    {
        if (!await db.Cinemas.AnyAsync(c => c.Id == id, ct))
            throw new ServiceException(404, "Không tìm thấy rạp.");
        var now = DateTime.UtcNow;
        var movies = await db.Movies.AsNoTracking().Where(movie => movie.Status == "NowShowing" && db.Showtimes.Any(s =>
            s.MovieId == movie.Id && s.Auditorium!.CinemaId == id && s.EndTimeUtc > now))
            .OrderBy(movie => movie.Title).ToListAsync(ct);
        return await MapMoviesAsync(movies, ct);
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

    private static object MapMovie(
        Movie movie,
        IReadOnlyDictionary<string, string[]> genresLookup,
        IReadOnlyDictionary<string, string[]> castLookup)
    {
        var details = DemoMovieDetails.GetValueOrDefault(movie.Id);
        var genres = genresLookup.TryGetValue(movie.Id, out var dbGenres) && dbGenres.Length > 0
            ? dbGenres
            : ExtraGenres.GetValueOrDefault(movie.Id) ?? details?.Genres ?? ["Tình cảm"];
        var cast = castLookup.TryGetValue(movie.Id, out var dbCast) && dbCast.Length > 0
            ? dbCast
            : ExtraCast.GetValueOrDefault(movie.Id) ?? details?.Cast ?? [];

        return new
        {
            movie.Id,
            movie.Title,
            movie.OriginalTitle,
            movie.PosterUrl,
            movie.BackdropUrl,
            TrailerUrl = string.IsNullOrWhiteSpace(movie.TrailerUrl) ? details?.TrailerUrl ?? "" : movie.TrailerUrl,
            movie.DurationMinutes,
            movie.AgeRating,
            movie.ReleaseDate,
            movie.Rating,
            movie.Status,
            movie.IsHot,
            movie.Description,
            movie.Director,
            Genres = genres,
            Cast = cast,
            PlaceholderColorHex = details?.PlaceholderColorHex ?? "#800020"
        };
    }

    private object Map(Showtime showtime) => new
    {
        showtime.Id,
        showtime.MovieId,
        CinemaId = showtime.Auditorium?.CinemaId ?? "",
        showtime.AuditoriumId,
        AuditoriumName = showtime.Auditorium?.Name ?? "",
        StartTime = new DateTimeOffset(DateTime.SpecifyKind(showtime.StartTimeUtc, DateTimeKind.Utc)).ToOffset(TimeSpan.FromHours(7)),
        showtime.Format,
        showtime.Language,
        BasePrice = pricing.BasePrice(showtime)
    };
    private static readonly IReadOnlyDictionary<string, string[]> ExtraGenres = new Dictionary<string, string[]>
    {
        ["m13"] = ["Hài", "Gia đình", "Tâm lý"],
        ["m14"] = ["Tình cảm", "Hài"],
        ["m15"] = ["Hoạt hình", "Giả tưởng", "Gia đình", "Phiêu lưu"],
        ["m16"] = ["Hoạt hình", "Hài", "Phiêu lưu"],
        ["m17"] = ["Hoạt hình", "Gia đình", "Phiêu lưu"],
        ["m18"] = ["Hoạt hình", "Bí ẩn", "Hồi hộp"],
        ["m19"] = ["Hoạt hình", "Phiêu lưu", "Gia đình"],
        ["m20"] = ["Kinh dị"],
        ["m21"] = ["Hành động", "Khoa học viễn tưởng", "Siêu anh hùng"],
        ["m22"] = ["Hoạt hình", "Giả tưởng", "Phiêu lưu"],
        ["m23"] = ["Hành động", "Phiêu lưu", "Hài"],
        ["m24"] = ["Hoạt hình", "Hài", "Gia đình"],
    };

    private static readonly IReadOnlyDictionary<string, string[]> ExtraCast = new Dictionary<string, string[]>
    {
        ["m13"] = ["Tuấn Trần", "Ma Ran Đô", "Lương Thế Thành", "Sally Hồng Anh", "Khuyến Dương"],
        ["m14"] = ["Thúy Ngân", "Steven Nguyễn", "Ngô Kiến Huy", "Otis"],
        ["m15"] = ["Hailee Steinfeld", "Rashida Jones", "Jodie Foster", "Walton Goggins"],
        ["m16"] = ["Nguyễn Anh Tú", "Nguyễn Đình Thanh Tâm", "Trần Khánh Hoàng"],
        ["m17"] = ["Lee Sun", "Ham Su-jeong"],
        ["m18"] = ["Minami Takayama", "Wakana Yamazaki", "Rikiya Koyama", "Akemi Okamura"],
        ["m19"] = ["Sergey Burunov", "Timofei Tribuntsev", "Regina Todorenko"],
        ["m20"] = ["Zinzeer Satida Sripromma", "P Ekkapop Tata", "Ryu Ingkarat Damrongsakkul"],
        ["m21"] = ["Ryutaro Imai", "Kohei Nagata", "Maho Horiguchi", "Yuki Furukawa"],
        ["m22"] = ["Peyton Elizabeth Lee", "Jacob Tremblay", "Carey Mulligan", "Mahershala Ali", "Angela Bassett"],
        ["m23"] = ["Dwayne Johnson", "Jack Black", "Kevin Hart", "Karen Gillan"],
        ["m24"] = ["Jason Sudeikis", "Josh Gad", "Rachel Bloom", "Danny McBride"],
    };
}