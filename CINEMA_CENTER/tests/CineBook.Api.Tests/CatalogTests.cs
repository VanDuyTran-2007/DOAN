using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CineBook.Services.Mock;

namespace CineBook.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class CatalogTests(ApiFixture api)
{
    private static readonly TimeSpan Vn = TimeSpan.FromHours(7);

    [Fact(DisplayName = "TC01 /health trả 200 khi kết nối được database")]
    public async Task Health()
    {
        using var client = api.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }

    [Fact(DisplayName = "TC02 Danh sách phim đủ, không trùng Id, đủ thông tin cơ bản")]
    public async Task MoviesAreComplete()
    {
        using var client = api.CreateClient();
        var movies = (await client.GetFromJsonAsync<JsonElement[]>("/api/movies"))!;

        Assert.Equal(MockData.Movies.Count, movies.Length);
        Assert.Equal(movies.Length, movies.Select(m => m.GetProperty("id").GetString()).Distinct().Count());
        foreach (var movie in movies)
        {
            var id = movie.GetProperty("id").GetString();
            Assert.False(string.IsNullOrWhiteSpace(movie.GetProperty("title").GetString()), id);
            Assert.False(string.IsNullOrWhiteSpace(movie.GetProperty("posterUrl").GetString()), id);
            Assert.True(movie.GetProperty("durationMinutes").GetInt32() is > 0 and < 300, id);
            Assert.Contains(movie.GetProperty("status").GetString(), new[] { "NowShowing", "ComingSoon" });
            Assert.NotEmpty(movie.GetProperty("genres").EnumerateArray());
            Assert.True(movie.GetProperty("rating").GetDouble() is >= 0 and <= 10, id);
        }
    }

    [Fact(DisplayName = "TC03 Thể loại phim trả về khớp dữ liệu gốc của phim")]
    public async Task GenresMatchMovieData()
    {
        using var client = api.CreateClient();
        var movies = (await client.GetFromJsonAsync<JsonElement[]>("/api/movies"))!;
        foreach (var source in MockData.Movies)
        {
            var movie = movies.Single(m => m.GetProperty("id").GetString() == source.Id);
            var genres = movie.GetProperty("genres").EnumerateArray().Select(g => g.GetString()).ToArray();
            Assert.True(source.Genres.SequenceEqual(genres), $"{source.Id}: [{string.Join(", ", genres)}] khác [{string.Join(", ", source.Genres)}]");
        }
    }

    [Fact(DisplayName = "TC04 Mọi rạp thuộc một hãng có thật")]
    public async Task CinemasHaveBrands()
    {
        using var client = api.CreateClient();
        var brands = (await client.GetFromJsonAsync<JsonElement[]>("/api/brands"))!.Select(b => b.GetProperty("id").GetString()).ToHashSet();
        var cinemas = (await client.GetFromJsonAsync<JsonElement[]>("/api/cinemas"))!;
        Assert.NotEmpty(cinemas);
        Assert.All(cinemas, c => Assert.Contains(c.GetProperty("brandId").GetString(), brands));
    }

    [Fact(DisplayName = "TC05 Lọc suất chiếu theo ngày chỉ trả suất của ngày đó (giờ Việt Nam)")]
    public async Task ShowtimesByDate()
    {
        using var client = api.CreateClient();
        var day = DateTimeOffset.UtcNow.ToOffset(Vn).Date.AddDays(1);
        var showtimes = (await client.GetFromJsonAsync<JsonElement[]>($"/api/showtimes?date={day:yyyy-MM-dd}"))!;
        Assert.NotEmpty(showtimes);
        Assert.All(showtimes, s => Assert.Equal(day, s.GetProperty("startTime").GetDateTimeOffset().ToOffset(Vn).Date));
    }

    [Fact(DisplayName = "TC06 Lọc suất chiếu theo phim và rạp")]
    public async Task ShowtimesByMovieAndCinema()
    {
        using var client = api.CreateClient();
        var any = api.NextShowtime();
        var movieId = any.GetProperty("movieId").GetString();
        var cinemaId = any.GetProperty("cinemaId").GetString();
        var showtimes = (await client.GetFromJsonAsync<JsonElement[]>($"/api/showtimes?movieId={movieId}&cinemaId={cinemaId}"))!;
        Assert.NotEmpty(showtimes);
        Assert.All(showtimes, s =>
        {
            Assert.Equal(movieId, s.GetProperty("movieId").GetString());
            Assert.Equal(cinemaId, s.GetProperty("cinemaId").GetString());
        });
    }

    [Fact(DisplayName = "TC07 Giá vé cơ bản theo định dạng, cuối tuần và ngày lễ")]
    public async Task BasePriceRules()
    {
        using var client = api.CreateClient();
        var showtimes = (await client.GetFromJsonAsync<JsonElement[]>("/api/showtimes"))!;
        foreach (var s in showtimes)
        {
            var start = s.GetProperty("startTime").GetDateTimeOffset().ToOffset(Vn);
            decimal expected = s.GetProperty("format").GetString() switch
            {
                "TwoD" => 85_000, "ThreeD" => 120_000, "IMAX" => 150_000, "FourDX" => 170_000,
                var other => throw new Xunit.Sdk.XunitException($"Định dạng lạ: {other}")
            };
            var holiday = (start.Month, start.Day) is (1, 1) or (4, 30) or (5, 1) or (9, 2);
            expected += holiday ? 20_000 : start.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? 10_000 : 0;
            Assert.Equal(expected, s.GetProperty("basePrice").GetDecimal());
        }
    }

    [Fact(DisplayName = "TC08 Suất chiếu không tồn tại trả 404")]
    public async Task UnknownShowtime()
    {
        using var client = api.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/showtimes/khong-co")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/showtimes/khong-co/seats")).StatusCode);
    }

    [Theory(DisplayName = "TC09 Tìm rạp gần với tọa độ sai trả 400")]
    [InlineData("lat=91&lng=106")]
    [InlineData("lat=10&lng=181")]
    [InlineData("lat=10&lng=106&radiusKm=0")]
    [InlineData("lat=10&lng=106&radiusKm=500")]
    [InlineData("lng=106")]
    public async Task NearbyRejectsBadInput(string query)
    {
        using var client = api.CreateClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/cinemas/nearby?{query}")).StatusCode);
    }

    [Fact(DisplayName = "TC10 Tìm rạp gần TP.HCM sắp xếp theo khoảng cách và trong bán kính")]
    public async Task NearbySorted()
    {
        using var client = api.CreateClient();
        var cinemas = (await client.GetFromJsonAsync<JsonElement[]>("/api/cinemas/nearby?lat=10.7769&lng=106.7009&radiusKm=30"))!;
        Assert.NotEmpty(cinemas);
        var distances = cinemas.Select(c => c.GetProperty("distanceKm").GetDouble()).ToArray();
        Assert.Equal(distances.Order(), distances);
        Assert.All(distances, d => Assert.InRange(d, 0, 30));
    }

    [Fact(DisplayName = "TC11 Phim theo rạp chỉ gồm phim đang chiếu; rạp sai trả 404")]
    public async Task MoviesAtCinema()
    {
        using var client = api.CreateClient();
        var cinemaId = api.NextShowtime().GetProperty("cinemaId").GetString();
        var movies = (await client.GetFromJsonAsync<JsonElement[]>($"/api/cinemas/{cinemaId}/movies"))!;
        Assert.NotEmpty(movies);
        Assert.All(movies, m => Assert.Equal("NowShowing", m.GetProperty("status").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/cinemas/khong-co/movies")).StatusCode);
    }

    [Fact(DisplayName = "TC12 Combo đủ 5 loại, sắp xếp theo giá tăng dần")]
    public async Task Combos()
    {
        using var client = api.CreateClient();
        var combos = (await client.GetFromJsonAsync<JsonElement[]>("/api/combos"))!;
        Assert.Equal(MockData.Combos.Count, combos.Length);
        var prices = combos.Select(c => c.GetProperty("price").GetDecimal()).ToArray();
        Assert.Equal(prices.Order(), prices);
    }

    [Fact(DisplayName = "TC13 Không còn endpoint mẫu WeatherForecast")]
    public async Task NoTemplateEndpoint()
    {
        using var client = api.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/WeatherForecast")).StatusCode);
    }
}
