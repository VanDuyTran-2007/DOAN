using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace CineBook.Api.Data;

public static class DbSeeder
{
    public static async Task SeedAsync(CineBookDbContext db)
    {
        await db.Database.EnsureCreatedAsync();

        // 1. Brands
        if (!await db.Brands.AnyAsync())
        {
            db.Brands.AddRange(
                new Brand { Id = "b-cgv", Name = "CGV Cinemas", LogoUrl = "", ThemeColorHex = "#E71A0F" },
                new Brand { Id = "b-lotte", Name = "Lotte Cinema", LogoUrl = "", ThemeColorHex = "#ED1C24" },
                new Brand { Id = "b-galaxy", Name = "Galaxy Cinema", LogoUrl = "", ThemeColorHex = "#F58220" },
                new Brand { Id = "b-bhd", Name = "BHD Star", LogoUrl = "", ThemeColorHex = "#509E2F" }
            );
            await db.SaveChangesAsync();
        }

        // 2. Cinemas
        if (!await db.Cinemas.AnyAsync())
        {
            db.Cinemas.AddRange(
                new Cinema
                {
                    Id = "c-cgv-vincom",
                    BrandId = "b-cgv",
                    Name = "CGV Vincom Center Đồng Khởi",
                    Address = "Tầng 3, 72 Lê Thánh Tôn, Bến Nghé",
                    City = "TP.HCM",
                    District = "Quận 1",
                    Latitude = 10.7781,
                    Longitude = 106.7019
                },
                new Cinema
                {
                    Id = "c-lotte-nam-sg",
                    BrandId = "b-lotte",
                    Name = "Lotte Cinema Nam Sài Gòn",
                    Address = "Tầng 3, Lotte Mart, 469 Nguyễn Hữu Thọ",
                    City = "TP.HCM",
                    District = "Quận 7",
                    Latitude = 10.7408,
                    Longitude = 106.7014
                },
                new Cinema
                {
                    Id = "c-galaxy-nguyen-du",
                    BrandId = "b-galaxy",
                    Name = "Galaxy Nguyễn Du",
                    Address = "116 Nguyễn Du, Bến Thành",
                    City = "TP.HCM",
                    District = "Quận 1",
                    Latitude = 10.7725,
                    Longitude = 106.6932
                },
                new Cinema
                {
                    Id = "c-bhd-bitexco",
                    BrandId = "b-bhd",
                    Name = "BHD Star Bitexco Icon68",
                    Address = "Tầng 3 & 4, Số 2 Hải Triều",
                    City = "TP.HCM",
                    District = "Quận 1",
                    Latitude = 10.7717,
                    Longitude = 106.7044
                }
            );
            await db.SaveChangesAsync();
        }

        // 3. Auditoriums & Seats
        if (!await db.Auditoriums.AnyAsync())
        {
            var cinemaIds = await db.Cinemas.Select(c => c.Id).ToListAsync();
            var auditoriums = new List<Auditorium>();
            var seats = new List<Seat>();
            string[] rowLabels = ["A", "B", "C", "D", "E", "F", "G", "H", "I", "J"];

            foreach (var cid in cinemaIds)
            {
                for (int room = 1; room <= 2; room++)
                {
                    var audId = $"{cid}-r{room}";
                    auditoriums.Add(new Auditorium
                    {
                        Id = audId,
                        CinemaId = cid,
                        Name = $"Phòng chiếu 0{room}",
                        TotalColumns = 15
                    });

                    for (int idx = 0; idx < rowLabels.Length; idx++)
                    {
                        var label = rowLabels[idx];
                        bool isCouple = idx == rowLabels.Length - 1;
                        bool isVip = idx is >= 5 and <= 7;

                        if (isCouple)
                        {
                            int[] starts = [1, 3, 5, 9, 11, 13];
                            for (int n = 0; n < starts.Length; n++)
                            {
                                seats.Add(new Seat
                                {
                                    Id = $"{audId}-{label}{n + 1}",
                                    AuditoriumId = audId,
                                    Row = label,
                                    Number = n + 1,
                                    Type = "Couple",
                                    GridColumn = starts[n],
                                    ColumnSpan = 2,
                                    IsAvailable = true
                                });
                            }
                        }
                        else
                        {
                            int num = 1;
                            for (int col = 1; col <= 15; col++)
                            {
                                if (col == 8) continue;
                                if (idx == 0 && (col == 1 || col == 15)) continue;
                                seats.Add(new Seat
                                {
                                    Id = $"{audId}-{label}{num++}",
                                    AuditoriumId = audId,
                                    Row = label,
                                    Number = num - 1,
                                    Type = isVip ? "Vip" : "Standard",
                                    GridColumn = col,
                                    ColumnSpan = 1,
                                    IsAvailable = true
                                });
                            }
                        }
                    }
                }
            }

            db.Auditoriums.AddRange(auditoriums);
            await db.SaveChangesAsync();

            db.Seats.AddRange(seats);
            await db.SaveChangesAsync();
        }

        // 4. Genres (Bảng cha phải có dữ liệu trước khi gán vào MovieGenres)
        if (!await db.Genres.AnyAsync())
        {
            string[] genreNames =
            [
                "Hành động", "Tội phạm", "Khoa học viễn tưởng", "Phiêu lưu",
                "Hoạt hình", "Gia đình", "Tình cảm", "Âm nhạc", "Trinh thám", "Tâm lý"
            ];
            db.Genres.AddRange(genreNames.Select(name => new Genre { Name = name }));
            await db.SaveChangesAsync();
        }

        // 5. Movies, MovieGenres & MovieCast
        if (!await db.Movies.AnyAsync())
        {
            var movies = new List<Movie>
            {
                new()
                {
                    Id = "m01",
                    Title = "Bóng Đêm Thành Phố",
                    OriginalTitle = "City of Shadows",
                    PosterUrl = "pack://application:,,,/poster/m01.jpg",
                    BackdropUrl = "pack://application:,,,/poster/m01.jpg",
                    DurationMinutes = 128,
                    AgeRating = "T16",
                    ReleaseDate = new DateOnly(2026, 11, 15),
                    Rating = 8.6,
                    Status = "NowShowing",
                    IsHot = true,
                    Description = "Cuộc đối đầu nghẹt thở giữa đội đặc nhiệm ngầm và băng nhóm tội phạm công nghệ cao giữa lòng đô thị về đêm.",
                    Director = "Trần Thanh Phong"
                },
                new()
                {
                    Id = "m02",
                    Title = "Hành Tinh Cát: Khải Huyền",
                    OriginalTitle = "Dune: Revelation",
                    PosterUrl = "pack://application:,,,/poster/m02.jpg",
                    BackdropUrl = "pack://application:,,,/poster/m02.jpg",
                    DurationMinutes = 155,
                    AgeRating = "T13",
                    ReleaseDate = new DateOnly(2026, 11, 20),
                    Rating = 9.1,
                    Status = "NowShowing",
                    IsHot = true,
                    Description = "Hành trình chinh phục vùng đất sa mạc huyền bí và cuộc chiến giành quyền kiểm soát nguồn năng lượng vũ trụ.",
                    Director = "Denis Villeneuve"
                },
                new()
                {
                    Id = "m03",
                    Title = "Vùng Biển Xanh Thẳm",
                    OriginalTitle = "Deep Blue Horizon",
                    PosterUrl = "pack://application:,,,/poster/m03.jpg",
                    BackdropUrl = "pack://application:,,,/poster/m03.jpg",
                    DurationMinutes = 112,
                    AgeRating = "P",
                    ReleaseDate = new DateOnly(2026, 11, 22),
                    Rating = 8.2,
                    Status = "NowShowing",
                    IsHot = false,
                    Description = "Chuyến phiêu lưu kỳ thú dưới đáy đại dương của nhóm nhà thám hiểm trẻ tuổi.",
                    Director = "Lê Hoàng Nam"
                },
                new()
                {
                    Id = "m04",
                    Title = "Bản Giao Hưởng Mùa Thu",
                    OriginalTitle = "Autumn Symphony",
                    PosterUrl = "pack://application:,,,/poster/m04.jpg",
                    BackdropUrl = "pack://application:,,,/poster/m04.jpg",
                    DurationMinutes = 118,
                    AgeRating = "T13",
                    ReleaseDate = new DateOnly(2026, 11, 25),
                    Rating = 8.4,
                    Status = "NowShowing",
                    IsHot = true,
                    Description = "Câu chuyện tình yêu lãng mạn đan xen những giai điệu dương cầm đầy cảm xúc tại Đà Lạt.",
                    Director = "Nguyễn Quang Dũng"
                },
                new()
                {
                    Id = "m05",
                    Title = "Chiến Binh Lửa",
                    OriginalTitle = "Flame Warrior",
                    PosterUrl = "pack://application:,,,/poster/m05.jpg",
                    BackdropUrl = "pack://application:,,,/poster/m05.jpg",
                    DurationMinutes = 134,
                    AgeRating = "T18",
                    ReleaseDate = new DateOnly(2026, 12, 18),
                    Rating = 0,
                    Status = "ComingSoon",
                    IsHot = true,
                    Description = "Siêu phẩm hành động võ thuật mãn nhãn với những pha rượt đuổi nghẹt thở.",
                    Director = "Charlie Nguyễn"
                },
                new()
                {
                    Id = "m06",
                    Title = "Bí Mật Chuyến Tàu Đêm",
                    OriginalTitle = "Midnight Express Mystery",
                    PosterUrl = "pack://application:,,,/poster/m06.jpg",
                    BackdropUrl = "pack://application:,,,/poster/m06.jpg",
                    DurationMinutes = 121,
                    AgeRating = "T16",
                    ReleaseDate = new DateOnly(2026, 12, 24),
                    Rating = 0,
                    Status = "ComingSoon",
                    IsHot = false,
                    Description = "Vụ án bí ẩn xảy ra trên chuyến tàu xuyên đêm buộc mọi hành khách phải tự minh oan.",
                    Director = "Victor Vũ"
                }
            };

            db.Movies.AddRange(movies);
            await db.SaveChangesAsync();

            db.MovieGenres.AddRange(
                new MovieGenre { MovieId = "m01", Genre = "Hành động" },
                new MovieGenre { MovieId = "m01", Genre = "Tội phạm" },
                new MovieGenre { MovieId = "m02", Genre = "Khoa học viễn tưởng" },
                new MovieGenre { MovieId = "m02", Genre = "Phiêu lưu" },
                new MovieGenre { MovieId = "m03", Genre = "Hoạt hình" },
                new MovieGenre { MovieId = "m03", Genre = "Gia đình" },
                new MovieGenre { MovieId = "m04", Genre = "Tình cảm" },
                new MovieGenre { MovieId = "m04", Genre = "Âm nhạc" },
                new MovieGenre { MovieId = "m05", Genre = "Hành động" },
                new MovieGenre { MovieId = "m06", Genre = "Trinh thám" },
                new MovieGenre { MovieId = "m06", Genre = "Tâm lý" }
            );

            db.MovieCast.AddRange(
                new MovieCast { MovieId = "m01", ActorName = "Lâm Vỹ", SortOrder = 1 },
                new MovieCast { MovieId = "m01", ActorName = "Ngọc Hân", SortOrder = 2 },
                new MovieCast { MovieId = "m01", ActorName = "Quốc Bảo", SortOrder = 3 },
                new MovieCast { MovieId = "m02", ActorName = "Timothée Chalamet", SortOrder = 1 },
                new MovieCast { MovieId = "m02", ActorName = "Zendaya", SortOrder = 2 },
                new MovieCast { MovieId = "m03", ActorName = "Minh Khang", SortOrder = 1 },
                new MovieCast { MovieId = "m04", ActorName = "Kaity Nguyễn", SortOrder = 1 },
                new MovieCast { MovieId = "m04", ActorName = "Trần Nghĩa", SortOrder = 2 },
                new MovieCast { MovieId = "m05", ActorName = "Johnny Trí Nguyễn", SortOrder = 1 },
                new MovieCast { MovieId = "m06", ActorName = "Thuận Nguyễn", SortOrder = 1 }
            );

            await db.SaveChangesAsync();
        }

        // 6. Showtimes (tạo suất chiếu cho 3 ngày tới)
        if (!await db.Showtimes.AnyAsync())
        {
            var nowShowingMovies = await db.Movies.Where(m => m.Status == "NowShowing").ToListAsync();
            var auditoriums = await db.Auditoriums.ToListAsync();
            var showtimes = new List<Showtime>();
            int[] hours = [9, 13, 17, 20];
            var baseDate = DateTime.UtcNow.Date;

            for (int day = 0; day < 3; day++)
            {
                foreach (var aud in auditoriums)
                {
                    for (int hIdx = 0; hIdx < hours.Length; hIdx++)
                    {
                        var movie = nowShowingMovies[(hIdx + day) % nowShowingMovies.Count];
                        var startUtc = baseDate.AddDays(day).AddHours(hours[hIdx] - 7);
                        showtimes.Add(new Showtime
                        {
                            Id = $"st-{aud.Id}-d{day}-h{hours[hIdx]}",
                            MovieId = movie.Id,
                            AuditoriumId = aud.Id,
                            StartTimeUtc = startUtc,
                            EndTimeUtc = startUtc.AddMinutes(movie.DurationMinutes),
                            Format = hIdx % 2 == 0 ? "TwoD" : "IMAX",
                            Language = "Subtitled",
                            BasePrice = hIdx >= 2 ? 95000m : 75000m
                        });
                    }
                }
            }

            db.Showtimes.AddRange(showtimes);
            await db.SaveChangesAsync();
        }

        // 7. Combos
        if (!await db.Combos.AnyAsync())
        {
            db.Combos.AddRange(
                new Combo { Id = "cb01", Name = "Solo Combo", Description = "1 Bắp ngọt vừa + 1 Coca-Cola lớn", Price = 79000m },
                new Combo { Id = "cb02", Name = "Couple Combo", Description = "1 Bắp lớn + 2 Nước ngọt lớn", Price = 109000m },
                new Combo { Id = "cb03", Name = "Caramel Lover", Description = "1 Bắp Caramel lớn + 2 Nước ngọt", Price = 119000m },
                new Combo { Id = "cb04", Name = "Family Pack", Description = "2 Bắp lớn + 4 Nước ngọt + 1 Snack", Price = 189000m }
            );
            await db.SaveChangesAsync();
        }
    }
}