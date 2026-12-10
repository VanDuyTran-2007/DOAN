extern alias api;

using System.Reflection;
using CineBook.Models;
using CineBook.Services;
using CineBook.Services.Mock;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ApiDb = api::CineBook.Api.Data.CineBookDbContext;
using ApiProgram = api::Program;

namespace CineBook.App.Tests;

/// <summary>Chạy API thật trên database tạm để app gọi vào bằng chính các service của app.</summary>
public sealed class LiveApiFixture : IAsyncLifetime
{
    private readonly string _database = "CineBookAppTest_" + Guid.NewGuid().ToString("N")[..8];
    private WebApplicationFactory<ApiProgram> _factory = null!;

    public async Task InitializeAsync()
    {
        Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection",
            $"Server=localhost;Database={_database};Trusted_Connection=True;TrustServerCertificate=True;");
        Environment.SetEnvironmentVariable("CineBook__EnableDemoPayments", "true");
        Environment.SetEnvironmentVariable("Logging__LogLevel__Default", "Warning");
        Environment.SetEnvironmentVariable("Logging__LogLevel__Microsoft.EntityFrameworkCore", "None");
        _factory = new WebApplicationFactory<ApiProgram>().WithWebHostBuilder(b => b.UseEnvironment("Testing"));
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApiDb>();
        Assert.Contains(_database, db.Database.GetConnectionString());
        await db.Database.MigrateAsync();
        var seed = typeof(ApiDb).Assembly.GetType("CineBook.Api.Data.DemoDataSeeder")!
            .GetMethod("SeedAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        await (Task)seed.Invoke(null, [db, CancellationToken.None])!;
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
        SqlConnection.ClearAllPools();
        await using var connection = new SqlConnection("Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True;");
        await connection.OpenAsync();
        await using var drop = connection.CreateCommand();
        drop.CommandText = $"IF DB_ID('{_database}') IS NOT NULL BEGIN ALTER DATABASE [{_database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_database}]; END";
        await drop.ExecuteNonQueryAsync();
    }

    /// <summary>Một "máy" app: transport có cookie riêng như một người dùng.</summary>
    public ApiTransport NewTransport() => new(_factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost/"), HandleCookies = true, AllowAutoRedirect = false
    }));
}

public sealed class AppApiContractTests(LiveApiFixture live) : IClassFixture<LiveApiFixture>
{
    [Fact(DisplayName = "TC100 App đọc được phim đang chiếu/sắp chiếu từ API, khớp dữ liệu gốc")]
    public async Task Movies()
    {
        var catalog = new ApiCatalogService(live.NewTransport());
        var showing = await catalog.GetNowShowingAsync();
        var coming = await catalog.GetComingSoonAsync();
        Assert.Equal(MockData.Movies.Count(m => m.Status == MovieStatus.NowShowing), showing.Count);
        Assert.Equal(MockData.Movies.Count(m => m.Status == MovieStatus.ComingSoon), coming.Count);

        var source = MockData.Movies[0];
        var movie = await catalog.GetByIdAsync(source.Id);
        Assert.NotNull(movie);
        Assert.Equal(source.Title, movie.Title);
        Assert.Equal(source.PosterUrl, movie.PosterUrl);
        Assert.Equal(source.AgeRating, movie.AgeRating);
        Assert.Equal(source.DurationMinutes, movie.DurationMinutes);
        Assert.Equal(source.Genres, movie.Genres);
    }

    [Fact(DisplayName = "TC101 App lọc phim theo thể loại và tìm kiếm qua API")]
    public async Task GenreAndSearch()
    {
        var catalog = new ApiCatalogService(live.NewTransport());
        var genres = await catalog.GetGenresAsync();
        Assert.NotEmpty(genres);
        var page = await catalog.GetByGenreAsync(new MovieQuery { Genre = genres[0], Page = 1, PageSize = 50 });
        Assert.NotEmpty(page.Items);
        Assert.All(page.Items, m => Assert.Contains(genres[0], m.Genres));
        Assert.NotEmpty(await catalog.SearchAsync(MockData.Movies[0].Title[..4]));
    }

    [Fact(DisplayName = "TC102 App đọc rạp, suất chiếu, sơ đồ ghế qua API")]
    public async Task CinemasShowtimesSeats()
    {
        var transport = live.NewTransport();
        var catalog = new ApiCatalogService(transport);
        var cinemas = await catalog.GetCinemasAsync(new CinemaFilter());
        Assert.Equal(MockData.Cinemas.Count, cinemas.Count);

        var movie = (await catalog.GetNowShowingAsync())[0];
        var tomorrow = DateTimeOffset.UtcNow.ToOffset(MockData.VnOffset).Date.AddDays(1);
        var showtimes = await catalog.GetShowtimesAsync(movie.Id, null, tomorrow);
        Assert.NotEmpty(showtimes);
        Assert.All(showtimes, s => Assert.Equal(tomorrow, s.StartTime.ToOffset(MockData.VnOffset).Date));

        var seats = await new ApiReservationService(transport).GetSeatMapAsync(showtimes[0].Id);
        Assert.Equal(10, seats.Rows.Count);
        Assert.All(seats.Rows.SelectMany(r => r.Seats), s => Assert.Equal(SeatStatus.Available, s.Status));
        Assert.Contains(seats.Rows.SelectMany(r => r.Seats), s => s.Type == SeatType.Couple);
    }

    [Fact(DisplayName = "TC103 Luồng app: đăng ký → giữ ghế → tạo đơn → thanh toán → Vé của tôi")]
    public async Task BookingFlowThroughAppServices()
    {
        var transport = live.NewTransport();
        var account = new ApiAccountService(transport, new AppState(), new MockLocationService());
        var email = $"app{Guid.NewGuid():N}@cinebook.test";
        var signUp = await account.SignUpAsync(new SignUpRequest("Người Dùng App", email,
            "09" + Random.Shared.Next(0, 100_000_000).ToString("D8"), new DateTime(2001, 5, 20), "MatKhau123!"));
        Assert.True(signUp.Success, signUp.Error);
        Assert.Equal(email, account.CurrentUser?.Email);

        var catalog = new ApiCatalogService(transport);
        var reservations = new ApiReservationService(transport);
        var movie = (await catalog.GetNowShowingAsync())[1];
        var day = DateTimeOffset.UtcNow.ToOffset(MockData.VnOffset).Date.AddDays(2);
        var showtime = (await catalog.GetShowtimesAsync(movie.Id, null, day))[0];
        var map = await reservations.GetSeatMapAsync(showtime.Id);
        var seats = map.Rows.Single(r => r.Label == "E").Seats.Take(2).Select(s => s.Id).ToArray();

        var hold = await reservations.HoldSeatsAsync(showtime.Id, seats);
        var combos = await reservations.GetCombosAsync();
        var booking = await reservations.CreateBookingAsync(new CreateBookingRequest(showtime.Id, hold.HoldId, seats,
            new Dictionary<string, int> { [combos[0].Id] = 1 }));
        Assert.Equal(2 * showtime.BasePrice + combos[0].Price, booking.TotalAmount);

        var payment = await reservations.ConfirmPaymentAsync(booking.Id, PaymentMethod.ZaloPay);
        Assert.True(payment.Success, payment.Error);

        var tickets = await reservations.GetMyTicketsAsync();
        var ticket = Assert.Single(tickets);
        Assert.Equal(booking.Code, ticket.Code);
        Assert.Equal(movie.Title, ticket.MovieTitle);
        Assert.Equal(2, ticket.SeatLabels.Count);

        var after = await reservations.GetSeatMapAsync(showtime.Id);
        Assert.All(after.Rows.SelectMany(r => r.Seats).Where(s => seats.Contains(s.Id)), s => Assert.Equal(SeatStatus.Booked, s.Status));
    }

    [Fact(DisplayName = "TC104 App báo lỗi rõ ràng khi sai mật khẩu hoặc trùng email")]
    public async Task AuthErrors()
    {
        var first = new ApiAccountService(live.NewTransport(), new AppState(), new MockLocationService());
        var email = $"app{Guid.NewGuid():N}@cinebook.test";
        Assert.True((await first.SignUpAsync(new SignUpRequest("Người Dùng App", email, "0987654321", new DateTime(2001, 5, 20), "MatKhau123!"))).Success);

        var second = new ApiAccountService(live.NewTransport(), new AppState(), new MockLocationService());
        var duplicate = await second.SignUpAsync(new SignUpRequest("Người Khác", email, "0987654322", new DateTime(2001, 5, 20), "MatKhau123!"));
        Assert.False(duplicate.Success);
        Assert.False(string.IsNullOrWhiteSpace(duplicate.Error));

        var wrong = await second.SignInAsync(email, "SaiMatKhau1");
        Assert.False(wrong.Success);
        Assert.True(wrong.InvalidCredentials);
        Assert.Null(second.CurrentUser);
    }
}
