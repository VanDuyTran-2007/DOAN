using CineBook.Services.Mock;
using Microsoft.EntityFrameworkCore;
using MovieStatus = CineBook.Models.MovieStatus;
using SeatType = CineBook.Models.SeatType;

namespace CineBook.Api.Data;

internal static class DemoDataSeeder
{
    private const int AuditoriumCount = 3;
    private const int TotalColumns = 15;
    private const int DefaultWeeksAhead = 2;
    private static readonly TimeOnly[] WeeklySlots = [new(9, 30), new(12, 30), new(15, 30), new(18, 30), new(21, 30)];
    private static readonly int[] CoupleSeatColumns = [1, 3, 5, 9, 11, 13];

    internal static async Task SeedAsync(CineBookDbContext db, CancellationToken ct)
    {
        var brands = MockData.Brands.Select(brand => new Brand
        {
            Id = brand.Id, Name = brand.Name, LogoUrl = brand.LogoUrl, ThemeColorHex = brand.ThemeColorHex
        });
        var cinemas = MockData.Cinemas.Select(cinema => new Cinema
        {
            Id = cinema.Id, BrandId = cinema.BrandId, Name = cinema.Name, Address = cinema.Address,
            City = cinema.City, District = cinema.District, Latitude = cinema.Latitude, Longitude = cinema.Longitude
        });
        var movies = MockData.Movies.Select(movie => new Movie
        {
            Id = movie.Id, Title = movie.Title, OriginalTitle = movie.OriginalTitle, PosterUrl = movie.PosterUrl,
            BackdropUrl = movie.BackdropUrl, DurationMinutes = movie.DurationMinutes,
            AgeRating = movie.AgeRating.ToString(), ReleaseDate = DateOnly.FromDateTime(movie.ReleaseDate),
            Rating = movie.Rating, Status = movie.Status.ToString(), IsHot = movie.IsHot,
            Description = movie.Description, Director = movie.Director
        });
        var combos = MockData.Combos.Select(combo => new Combo
        {
            Id = combo.Id, Name = combo.Name, Description = combo.Description, Price = combo.Price, ImageUrl = combo.ImageUrl
        });
        var auditoriums = MockData.Cinemas.SelectMany(cinema =>
            Enumerable.Range(1, AuditoriumCount).Select(room => new Auditorium
            {
                Id = $"{cinema.Id}-r{room}", CinemaId = cinema.Id, Name = $"Phòng {room}", TotalColumns = TotalColumns
            })).ToArray();
        await AddMissingAsync(db.Brands, brands, brand => brand.Id, ct);
        await AddMissingAsync(db.Cinemas, cinemas, cinema => cinema.Id, ct);
        await AddMissingAsync(db.Movies, movies, movie => movie.Id, ct);
        await AddMissingAsync(db.Combos, combos, combo => combo.Id, ct);
        await AddMissingAsync(db.Auditoriums, auditoriums, room => room.Id, ct);
        await AddMissingAsync(db.Seats, auditoriums.SelectMany(BuildSeats), seat => seat.Id, ct);
        await AddMovieDetailsAsync(db, ct);
        await db.SaveChangesAsync(ct);
        await AddShowtimesAsync(db, CinemaToday(), ct);
        await db.SaveChangesAsync(ct);
    }

    private static async Task AddMovieDetailsAsync(CineBookDbContext db, CancellationToken ct)
    {
        var withGenres = (await db.MovieGenres.Select(row => row.MovieId).Distinct().ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var withCast = (await db.MovieCast.Select(row => row.MovieId).Distinct().ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var genres = (await db.Genres.Select(row => row.Name).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var movie in MockData.Movies)
        {
            if (!withGenres.Contains(movie.Id))
                foreach (var name in movie.Genres.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (genres.Add(name)) db.Genres.Add(new Genre { Name = name });
                    db.MovieGenres.Add(new MovieGenre { MovieId = movie.Id, Genre = name });
                }
            if (!withCast.Contains(movie.Id))
                db.MovieCast.AddRange(movie.Cast.Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select((actor, index) => new MovieCast { MovieId = movie.Id, ActorName = actor, SortOrder = index + 1 }));
        }
    }

    internal static DateOnly CinemaToday() => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(MockData.VnOffset).Date);

    internal static DateOnly WeekMonday(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));

    internal static async Task<int> AddShowtimesAsync(
        CineBookDbContext db, DateOnly today, CancellationToken ct, int weeksAhead = DefaultWeeksAhead)
    {
        var monday = WeekMonday(today);
        var totalDays = Math.Max(weeksAhead, 1) * 7;
        var start = new DateTimeOffset(monday.ToDateTime(TimeOnly.MinValue), MockData.VnOffset).UtcDateTime;
        var end = start.AddDays(totalDays);

        var movies = (await db.Movies.AsNoTracking()
            .Where(m => m.Status == "NowShowing")
            .ToListAsync(ct))
            .OrderBy(m => m.Id.Length)
            .ThenBy(m => m.Id, StringComparer.Ordinal)
            .ToArray();
        if (movies.Length == 0) return 0;

        var roomsByCinema = (await db.Auditoriums.AsNoTracking()
            .ToListAsync(ct))
            .GroupBy(a => a.CinemaId, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.OrderBy(a => a.Id, StringComparer.Ordinal).ToArray())
            .ToArray();
        if (roomsByCinema.Length == 0) return 0;

        var existing = await db.Showtimes.AsNoTracking()
            .Where(s => s.StartTimeUtc < end && s.EndTimeUtc > start).ToListAsync(ct);
        var byRoom = existing.ToLookup(s => s.AuditoriumId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var ids = existing.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);

        var added = 0;
        foreach (var candidate in BuildWeeklyShowtimes(monday, totalDays, movies, roomsByCinema))
        {
            if (!ids.Add(candidate.Id)) continue;
            if (!byRoom.TryGetValue(candidate.AuditoriumId, out var schedule))
                byRoom[candidate.AuditoriumId] = schedule = [];
            if (schedule.Any(s => candidate.StartTimeUtc < s.EndTimeUtc && s.StartTimeUtc < candidate.EndTimeUtc))
                continue;
            schedule.Add(candidate);
            db.Showtimes.Add(candidate);
            added++;
        }
        return added;
    }

    private static IEnumerable<Seat> BuildSeats(Auditorium room)
    {
        for (char row = 'A'; row <= 'J'; row++)
        {
            var type = row switch
            {
                'J' => SeatType.Couple,
                >= 'F' and <= 'H' => SeatType.Vip,
                _ => SeatType.Standard
            };
            var columns = row switch
            {
                'A' => Enumerable.Range(2, TotalColumns - 2).Where(column => column != 8),
                'J' => CoupleSeatColumns,
                _ => Enumerable.Range(1, TotalColumns).Where(column => column != 8)
            };
            foreach (var (column, index) in columns.Select((column, index) => (column, index)))
            {
                yield return new Seat
                {
                    Id = $"{room.Id}-{row}{index + 1}", AuditoriumId = room.Id, Row = row.ToString(),
                    Number = index + 1, Type = type.ToString(), GridColumn = column,
                    ColumnSpan = type == SeatType.Couple ? 2 : 1, IsAvailable = true
                };
            }
        }
    }

    private static IEnumerable<Showtime> BuildWeeklyShowtimes(
        DateOnly monday, int totalDays, Movie[] movies, Auditorium[][] roomsByCinema)
    {
        for (int cinemaIdx = 0; cinemaIdx < roomsByCinema.Length; cinemaIdx++)
        {
            var rooms = roomsByCinema[cinemaIdx];
            for (int dayOffset = 0; dayOffset < totalDays; dayOffset++)
            {
                var day = monday.AddDays(dayOffset);
                var dow = (dayOffset % 7) + 1; // 1 = Thứ 2 .. 7 = Chủ Nhật (lặp lại theo tuần)
                for (int slotIdx = 0; slotIdx < WeeklySlots.Length; slotIdx++)
                {
                    var startUtc = new DateTimeOffset(day.ToDateTime(WeeklySlots[slotIdx]), MockData.VnOffset).UtcDateTime;
                    for (int roomIdx = 0; roomIdx < rooms.Length; roomIdx++)
                    {
                        var movieIdx = (cinemaIdx + (dow - 1) * WeeklySlots.Length + slotIdx * rooms.Length + roomIdx) % movies.Length;
                        var movie = movies[movieIdx];
                        var duration = Math.Max(movie.DurationMinutes > 0 ? movie.DurationMinutes : 110, 60);
                        var format = ((movieIdx + slotIdx + roomIdx) % 10) switch
                        {
                            0 => "IMAX",
                            1 => "FourDX",
                            2 or 3 => "ThreeD",
                            _ => "TwoD"
                        };
                        var language = movie.Title.Contains("LT", StringComparison.OrdinalIgnoreCase) || (movieIdx + slotIdx) % 3 == 0
                            ? "Dubbed"
                            : "Subtitled";
                        var basePrice = format switch
                        {
                            "IMAX" => 150_000m,
                            "FourDX" => 170_000m,
                            "ThreeD" => 120_000m,
                            _ => 85_000m
                        } + (dow is 6 or 7 ? 10_000m : 0m);

                        var room = rooms[roomIdx];
                        yield return new Showtime
                        {
                            Id = $"st|{movie.Id}|{room.Id}|{day:yyyyMMdd}|s{slotIdx}",
                            MovieId = movie.Id,
                            AuditoriumId = room.Id,
                            StartTimeUtc = startUtc,
                            EndTimeUtc = startUtc.AddMinutes(duration),
                            Format = format,
                            Language = language,
                            BasePrice = basePrice
                        };
                    }
                }
            }
        }
    }

    private static async Task AddMissingAsync<TEntity>(
        DbSet<TEntity> table, IEnumerable<TEntity> source, Func<TEntity, string> key, CancellationToken ct)
        where TEntity : class
    {
        var rows = source.ToArray();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var keys = table.Select(row => EF.Property<string>(row, "Id"));
        foreach (var ids in rows.Select(key).Chunk(500))
        {
            known.UnionWith(await keys.Where(id => ids.Contains(id)).ToListAsync(ct));
        }
        table.AddRange(rows.Where(row => known.Add(key(row))));
    }
}
