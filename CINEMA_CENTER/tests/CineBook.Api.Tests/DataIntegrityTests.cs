using System.Text.RegularExpressions;
using CineBook.Api.Data;
using CineBook.Services.Mock;
using Microsoft.EntityFrameworkCore;

namespace CineBook.Api.Tests;

/// <summary>Kiểm tra dữ liệu demo (MockData), ảnh poster và dữ liệu đã seed vào database.</summary>
[Collection(ApiCollection.Name)]
public sealed class DataIntegrityTests(ApiFixture api)
{
    // Tìm thư mục App từ vị trí file test này (tests/CineBook.Api.Tests → ../../src/CineBook.App).
    private static readonly string AppFolder = FindAppFolder();

    private static string FindAppFolder([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "src", "CineBook.App"));

    private static string PosterFile(string url) =>
        Uri.UnescapeDataString(url.Replace("pack://application:,,,/", "", StringComparison.OrdinalIgnoreCase));

    [Fact(DisplayName = "TC60 Mọi poster/backdrop của phim có file ảnh và được khai báo Resource trong App")]
    public void PostersExistAndAreResources()
    {
        var csproj = File.ReadAllText(Path.Combine(AppFolder, "CineBook.App.csproj"));
        var resources = Regex.Matches(csproj, "<Resource Include=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        foreach (var movie in MockData.Movies)
            foreach (var url in new[] { movie.PosterUrl, movie.BackdropUrl }.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct())
            {
                if (!url.StartsWith("pack://application:,,,/", StringComparison.OrdinalIgnoreCase)) continue;
                var file = PosterFile(url);
                if (!File.Exists(Path.Combine(AppFolder, file))) problems.Add($"{movie.Id}: thiếu file {file}");
                else if (!resources.Contains(file)) problems.Add($"{movie.Id}: {file} chưa khai báo <Resource>");
            }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact(DisplayName = "TC61 Id phim, rạp, hãng, combo không trùng")]
    public void UniqueIds()
    {
        Assert.Equal(MockData.Movies.Count, MockData.Movies.Select(m => m.Id).Distinct().Count());
        Assert.Equal(MockData.Cinemas.Count, MockData.Cinemas.Select(c => c.Id).Distinct().Count());
        Assert.Equal(MockData.Brands.Count, MockData.Brands.Select(b => b.Id).Distinct().Count());
        Assert.Equal(MockData.Combos.Count, MockData.Combos.Select(c => c.Id).Distinct().Count());
    }

    [Fact(DisplayName = "TC62 Danh sách thể loại không có khoảng trắng thừa và chứa mọi thể loại của phim")]
    public void GenreList()
    {
        Assert.All(MockData.Genres, g => Assert.Equal(g.Trim(), g));
        var known = MockData.Genres.Select(g => g.Trim()).ToHashSet();
        var missing = MockData.Movies.SelectMany(m => m.Genres.Where(g => !known.Contains(g)).Select(g => $"{m.Id}: {g}")).ToArray();
        Assert.True(missing.Length == 0, string.Join(", ", missing));
    }

    [Fact(DisplayName = "TC63 Phim có tiêu đề, đạo diễn, mô tả, thời lượng hợp lệ; phim sắp chiếu có ngày khởi chiếu sau phim đang chiếu")]
    public void MovieFields()
    {
        var problems = new List<string>();
        foreach (var m in MockData.Movies)
        {
            if (string.IsNullOrWhiteSpace(m.Title)) problems.Add($"{m.Id}: thiếu tên");
            if (string.IsNullOrWhiteSpace(m.Description)) problems.Add($"{m.Id}: thiếu mô tả");
            if (string.IsNullOrWhiteSpace(m.Director)) problems.Add($"{m.Id}: thiếu đạo diễn");
            if (m.DurationMinutes is < 60 or > 240) problems.Add($"{m.Id}: thời lượng {m.DurationMinutes}");
            if (m.Genres.Count == 0) problems.Add($"{m.Id}: không có thể loại");
            if (m.Cast.Count != m.Cast.Distinct().Count()) problems.Add($"{m.Id}: diễn viên bị trùng");
            if (m.Status == Models.MovieStatus.ComingSoon && m.ReleaseDate.Date <= DateTime.Today)
                problems.Add($"{m.Id}: sắp chiếu nhưng ngày khởi chiếu {m.ReleaseDate:dd/MM/yyyy} đã qua");
            if (m.Status == Models.MovieStatus.NowShowing && m.ReleaseDate.Date > DateTime.Today)
                problems.Add($"{m.Id}: đang chiếu nhưng ngày khởi chiếu {m.ReleaseDate:dd/MM/yyyy} chưa tới");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact(DisplayName = "TC64 Rạp có tọa độ hợp lệ ở Việt Nam và thuộc hãng có thật")]
    public void Cinemas()
    {
        var brands = MockData.Brands.Select(b => b.Id).ToHashSet();
        Assert.All(MockData.Cinemas, c =>
        {
            Assert.Contains(c.BrandId, brands);
            Assert.InRange(c.Latitude, 8, 24);
            Assert.InRange(c.Longitude, 102, 110);
            Assert.False(string.IsNullOrWhiteSpace(c.Address), c.Id);
        });
    }

    [Fact(DisplayName = "TC65 Suất chiếu đã seed: không chồng giờ trong cùng phòng, đúng thời lượng phim, chỉ phim đang chiếu")]
    public async Task SeededShowtimes()
    {
        await api.WithDbAsync(async db =>
        {
            var showtimes = await db.Showtimes.AsNoTracking().Where(s => s.Id.StartsWith("st|")).ToListAsync();
            var movies = await db.Movies.AsNoTracking().ToDictionaryAsync(m => m.Id);
            Assert.NotEmpty(showtimes);
            var problems = new List<string>();
            foreach (var s in showtimes)
            {
                var movie = movies[s.MovieId];
                if (movie.Status != "NowShowing") problems.Add($"{s.Id}: phim {movie.Status}");
                if ((s.EndTimeUtc - s.StartTimeUtc).TotalMinutes != movie.DurationMinutes) problems.Add($"{s.Id}: sai giờ kết thúc");
            }
            foreach (var room in showtimes.GroupBy(s => s.AuditoriumId))
            {
                var ordered = room.OrderBy(s => s.StartTimeUtc).ToArray();
                for (var i = 1; i < ordered.Length; i++)
                    if (ordered[i].StartTimeUtc < ordered[i - 1].EndTimeUtc)
                        problems.Add($"{room.Key}: {ordered[i - 1].Id} chồng giờ với {ordered[i].Id}");
            }
            Assert.True(problems.Count == 0, string.Join("\n", problems.Take(20)));
        });
    }

    [Fact(DisplayName = "TC66 Mỗi phim đang chiếu có suất chiếu trong 7 ngày tới")]
    public async Task EveryNowShowingMovieHasShowtimes()
    {
        await api.WithDbAsync(async db =>
        {
            var now = DateTime.UtcNow;
            var withShowtimes = (await db.Showtimes.Where(s => s.StartTimeUtc > now).Select(s => s.MovieId).Distinct().ToListAsync()).ToHashSet();
            var missing = MockData.Movies.Where(m => m.Status == Models.MovieStatus.NowShowing && !withShowtimes.Contains(m.Id))
                .Select(m => m.Id).ToArray();
            Assert.True(missing.Length == 0, "Không có suất chiếu: " + string.Join(", ", missing));
        });
    }

    [Fact(DisplayName = "TC67 Thể loại và diễn viên đã seed vào bảng MovieGenres/MovieCast")]
    public async Task MovieDetailsSeeded()
    {
        await api.WithDbAsync(async db =>
        {
            var genres = await db.MovieGenres.Select(g => g.MovieId).Distinct().CountAsync();
            Assert.Equal(MockData.Movies.Count, genres);
            var cast = await db.MovieCast.Select(c => c.MovieId).Distinct().CountAsync();
            Assert.Equal(MockData.Movies.Count(m => m.Cast.Count > 0), cast);
        });
    }
}
