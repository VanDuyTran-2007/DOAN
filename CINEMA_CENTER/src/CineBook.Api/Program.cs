using CineBook.Api.Controllers;
using CineBook.Api.Data;
using CineBook.Api.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using System.Diagnostics;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

public class Program
{
    private static async Task Main(string[] args)
    {
        const string initDatabaseOption = "--init-db";
        const string importDatabaseOption = "--import-sql-server";
        bool initDatabase = args.Contains(initDatabaseOption);
        bool importDatabase = args.Contains(importDatabaseOption);
        var cinemaFeed = args.FirstOrDefault(arg => arg.StartsWith("--import-cinemas=", StringComparison.Ordinal));
        if (initDatabase && importDatabase)
            throw new ArgumentException("Chỉ dùng một trong hai lệnh --init-db hoặc --import-sql-server.");
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args.Where(arg => arg != initDatabaseOption && arg != importDatabaseOption && arg != cinemaFeed).ToArray(),
            ContentRootPath = AppContext.BaseDirectory
        });
        if (initDatabase || importDatabase)
        {
            builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
        }
        builder.Services.AddControllers();
        builder.Services.AddSignalR();
        builder.Services.AddSingleton<SeatUpdates>();
        builder.Services.AddSingleton<TicketPricing>();
        builder.Services.AddScoped<CatalogService>();
        builder.Services.AddScoped<ReservationService>();
        builder.Services.AddSingleton<DemoCheckoutLinks>();
        builder.Services.AddScoped<AccountService>();
        builder.Services.AddScoped<AccountAuthenticationService>();
        builder.Services.AddScoped<ExternalAccountService>();
        builder.Services.AddScoped<DesktopTokens>();
        builder.Services.AddScoped<CinemaSync>();
        builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
        builder.Services.AddSingleton<AccountPasswords>();
        var sqlServer = builder.Configuration.GetConnectionString("DefaultConnection")
                ?? "Server=localhost;Database=CineBookDB;Trusted_Connection=True;TrustServerCertificate=True;";
        var supabase = builder.Configuration.GetConnectionString("Supabase");
        var renderHost = builder.Configuration["RENDER_EXTERNAL_HOSTNAME"];
        if (!string.IsNullOrWhiteSpace(renderHost))
        {
            var renderDatabase = builder.Configuration.GetSection("Supabase");
            if (renderDatabase.Exists())
            {
                var host = renderDatabase["Host"]?.Trim();
                var username = renderDatabase["Username"]?.Trim();
                var password = renderDatabase["Password"];
                if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
                    throw new InvalidOperationException("Supabase settings: set Supabase__Host, Supabase__Username and Supabase__Password on Render.");
                supabase = new NpgsqlConnectionStringBuilder
                {
                    Host = host,
                    Port = 5432,
                    Database = "postgres",
                    Username = username,
                    Password = password,
                    SslMode = SslMode.VerifyFull,
                    RootCertificate = "/etc/secrets/supabase-ca.crt",
                    MaxPoolSize = 5
                }.ConnectionString;
            }
            if (string.IsNullOrWhiteSpace(supabase))
                throw new InvalidOperationException("Supabase settings: set Supabase__Host, Supabase__Username and Supabase__Password on Render.");
            ValidateRenderDatabaseSettings(supabase);
            builder.WebHost.UseUrls($"http://0.0.0.0:{builder.Configuration["PORT"] ?? "10000"}");
            builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
            builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
        }
        if (importDatabase)
        {
            if (string.IsNullOrWhiteSpace(sqlServer) || string.IsNullOrWhiteSpace(supabase))
                throw new InvalidOperationException("Cần chuỗi kết nối SQL Server và Supabase để chuyển dữ liệu.");
            await SupabaseImport.RunAsync(sqlServer, supabase);
            return;
        }
        builder.Services.AddSingleton<ExternalAuthFlows>();
        var authentication = builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.Cookie.Name = "CineBook.Session";
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.Events.OnValidatePrincipal = async context =>
            {
                var id = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                var version = context.Principal?.FindFirstValue("session_version");
                var db = context.HttpContext.RequestServices.GetRequiredService<CineBookDbContext>();
                if (Guid.TryParseExact(version, "N", out var sessionVersion) &&
                    await db.Users.AnyAsync(user => user.Id == id && !user.IsLocked && user.SessionVersion == sessionVersion,
                        context.HttpContext.RequestAborted))
                    return;
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync();
            };
        });
        authentication.AddCineBookProviders(builder.Configuration);
        DesktopTokens.Configure(authentication, builder.Configuration);
        builder.Services.AddAuthorization();
        void ConfigureSeeding(IServiceProvider provider, DbContextOptionsBuilder options)
        {
            if (initDatabase)
            {
                options.UseAsyncSeeding(async (context, _, ct) =>
                {
                    var db = (CineBookDbContext)context;
                    await provider.GetRequiredService<AccountPasswords>().UpgradeStoredPlaintextAsync(db, ct);
                    await DemoDataSeeder.SeedAsync(db, ct);
                });
            }
        }
        if (!string.IsNullOrWhiteSpace(supabase))
        {
            builder.Services.AddDbContext<CineBookDbContext, SupabaseDbContext>((provider, options) =>
            {
                SupabaseDbContext.Configure(options, supabase);
                ConfigureSeeding(provider, options);
            });
        }
        else
        {
            builder.Services.AddDbContext<CineBookDbContext>((provider, options) =>
            {
                options.UseSqlServer(sqlServer)
                       .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
                ConfigureSeeding(provider, options);
            });
        }
        if (!initDatabase)
        {
            builder.Services.AddHostedService<DemoScheduleWorker>();
            builder.Services.AddHostedService<ReservationCleanupWorker>();
        }
        WebApplication webApplication = builder.Build();
        if (cinemaFeed is not null)
        {
            await using var importApp = webApplication;
            await using var scope = webApplication.Services.CreateAsyncScope();
            var parts = cinemaFeed["--import-cinemas=".Length..].Split('|', 2);
            if (parts.Length != 2 || parts.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("Dùng --import-cinemas=<mã hãng>|<đường dẫn JSON>.");
            var count = await scope.ServiceProvider.GetRequiredService<CinemaSync>()
                .ImportAsync(new JsonCinemaProvider(parts[0], Path.GetFullPath(parts[1])), CancellationToken.None);
            Console.WriteLine($"Đã đồng bộ {count} rạp.");
            return;
        }
        if (initDatabase)
        {
            await using var initializationApp = webApplication;
            await using var scope = initializationApp.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CineBookDbContext>();
            await db.Database.MigrateAsync();
            await db.Movies.ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, "ComingSoon"));
            await db.Showtimes.ExecuteDeleteAsync();
            Console.WriteLine("Đã cập nhật schema và chuyển toàn bộ phim sang ComingSoon.");
            return;
        }
        if (string.IsNullOrWhiteSpace(renderHost))
            webApplication.UseHttpsRedirection();
        else
            webApplication.Use(async (context, next) =>
            {
                if (context.Request.Path != "/health")
                {
                    if (!string.Equals(context.Request.Host.Host, renderHost, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(context.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase))
                    {
                        context.Response.StatusCode = StatusCodes.Status400BadRequest;
                        return;
                    }
                    // Render terminates TLS and forwards requests to this container over HTTP.
                    context.Request.Scheme = "https";
                    context.Request.Host = new HostString(renderHost);
                }
                await next(context);
            });
        webApplication.UseAuthentication();
        webApplication.Use(async (context, next) =>
        {
            if (context.User.HasClaim("password_setup", "true") &&
                context.GetEndpoint()?.Metadata.GetMetadata<AllowDuringPasswordSetupAttribute>() is null)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { detail = "Hãy đặt mật khẩu trước khi tiếp tục." });
                return;
            }
            await next(context);
        });
        webApplication.UseAuthorization();
        webApplication.MapHub<SeatHub>("/hubs/seats");
        webApplication.Use(async (context, next) =>
        {
            try { await next(context); }
            catch (ServiceException ex) when (!context.Response.HasStarted)
            {
                await Results.Problem(statusCode: ex.Status, detail: ex.Message).ExecuteAsync(context);
            }
        });
        webApplication.MapGet("/health", async (CineBookDbContext db, CancellationToken ct) =>
        {
            try
            {
                await db.Database.OpenConnectionAsync(ct);
                await db.Database.CloseConnectionAsync();
                return Results.Ok();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Log diagnostic codes only. Connection errors can contain deployment details.
                var causes = new List<string>();
                for (Exception? cause = ex; cause is not null; cause = cause.InnerException)
                    causes.Add(cause is PostgresException pg
                        ? $"PostgresException (SQLSTATE {pg.SqlState})"
                        : cause.GetType().Name);
                var frames = new StackTrace(ex, false).GetFrames().Take(4).Select(frame =>
                {
                    var method = frame.GetMethod();
                    return $"{method?.DeclaringType?.FullName}.{method?.Name}";
                });
                webApplication.Logger.LogWarning("Health check database connection failed: {Causes}. Location: {Location}",
                    string.Join(" -> ", causes), string.Join(" -> ", frames));
                return Results.StatusCode(503);
            }
        });
        webApplication.MapControllers();
        await webApplication.RunAsync();
    }

    private static void ValidateRenderDatabaseSettings(string connectionString)
    {
        NpgsqlConnectionStringBuilder settings;
        try
        {
            settings = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            // Parser messages can include the raw input. Do not include the inner exception.
            throw new InvalidOperationException("Supabase settings: invalid ConnectionStrings__Supabase syntax or option value.");
        }

        if (string.IsNullOrWhiteSpace(settings.Host) || string.IsNullOrWhiteSpace(settings.Username)
            || string.IsNullOrWhiteSpace(settings.Database) || string.IsNullOrEmpty(settings.Password))
            throw new InvalidOperationException("Supabase settings: Host, Database, Username and Password are required.");
        if (settings.SslMode != SslMode.VerifyFull || string.IsNullOrWhiteSpace(settings.RootCertificate))
            throw new InvalidOperationException("Supabase settings: SSL Mode=VerifyFull and Root Certificate are required.");

        var certificates = new X509Certificate2Collection();
        try
        {
            certificates.ImportFromPemFile(settings.RootCertificate);
            if (certificates.Count == 0)
                throw new InvalidOperationException("Supabase settings: the CA file does not contain a PEM certificate.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            throw new InvalidOperationException($"Supabase settings: unable to read the CA file ({ex.GetType().Name}). Check Render Secret Files.");
        }
        finally
        {
            foreach (var certificate in certificates)
                certificate.Dispose();
        }
    }
}