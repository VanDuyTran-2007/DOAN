using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using CineBook.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CineBook.Api.Tests;

/// <summary>
/// Chạy API thật trên một database SQL Server tạm (localhost, Windows auth).
/// Database được tạo, migrate, seed dữ liệu demo khi bắt đầu và bị xóa khi kết thúc.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    private int _nextShowtime;
    private IReadOnlyList<JsonElement> _showtimes = [];

    public string DatabaseName { get; } = "CineBookTest_" + Guid.NewGuid().ToString("N")[..8];
    public string ConnectionString => $"Server=localhost;Database={DatabaseName};Trusted_Connection=True;TrustServerCertificate=True;";
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        // Program đọc cấu hình trước khi Build, nên truyền qua biến môi trường.
        Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", ConnectionString);
        Environment.SetEnvironmentVariable("CineBook__EnableDemoPayments", "true");
        Environment.SetEnvironmentVariable("Logging__LogLevel__Default", "Warning");
        // Bật phiên desktop (JWT) bằng một khóa ngẫu nhiên chỉ dùng cho lần chạy test.
        Environment.SetEnvironmentVariable("CineBook__JwtSigningKey", Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
        Environment.SetEnvironmentVariable("Logging__LogLevel__Microsoft.EntityFrameworkCore", "None");
        // Môi trường "Testing" không nạp user secrets, nên không thể trỏ nhầm sang database trên cloud.
        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseEnvironment("Testing"));

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CineBookDbContext>();
        Assert.Contains(DatabaseName, db.Database.GetConnectionString());
        await db.Database.MigrateAsync();
        var seed = typeof(CineBookDbContext).Assembly.GetType("CineBook.Api.Data.DemoDataSeeder")!
            .GetMethod("SeedAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        await (Task)seed.Invoke(null, [db, CancellationToken.None])!;

        using var client = CreateClient();
        _showtimes = (await client.GetFromJsonAsync<JsonElement[]>("/api/showtimes?upcoming=true"))!
            .Where(s => s.GetProperty("startTime").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddHours(1))
            .ToArray();
    }

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        SqlConnection.ClearAllPools();
        await using var connection = new SqlConnection("Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True;");
        await connection.OpenAsync();
        await using var drop = connection.CreateCommand();
        drop.CommandText = $"IF DB_ID('{DatabaseName}') IS NOT NULL BEGIN ALTER DATABASE [{DatabaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{DatabaseName}]; END";
        await drop.ExecuteNonQueryAsync();
    }

    public HttpClient CreateClient() => Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true
    });

    /// <summary>Mỗi test đặt vé dùng một suất chiếu riêng để không ảnh hưởng lẫn nhau.</summary>
    public JsonElement NextShowtime()
    {
        var index = Interlocked.Increment(ref _nextShowtime) - 1;
        Assert.True(index < _showtimes.Count, "Không đủ suất chiếu sắp tới để chạy test.");
        return _showtimes[index];
    }

    public async Task WithDbAsync(Func<CineBookDbContext, Task> action)
    {
        using var scope = Factory.Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<CineBookDbContext>());
    }

    /// <summary>Đăng ký một tài khoản mới, trả về client đã đăng nhập.</summary>
    public async Task<(HttpClient Client, string Email, string Phone, string Password)> SignUpAsync()
    {
        var client = CreateClient();
        var email = $"test{Guid.NewGuid():N}@cinebook.test";
        var phone = "09" + Random.Shared.Next(0, 100_000_000).ToString("D8");
        const string password = "MatKhau123!";
        var response = await client.PostAsJsonAsync("/api/auth/sign-up", new
        {
            FullName = "Người Kiểm Thử", Email = email, Phone = phone, Password = password, BirthDate = new DateTime(2000, 1, 1)
        });
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        return (client, email, phone, password);
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "API";
}
