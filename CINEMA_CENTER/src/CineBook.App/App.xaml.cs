using CineBook.Helpers;
using CineBook.Navigation;
using CineBook.Services;
using CineBook.Services.Interfaces;
using CineBook.Services.Mock;
using CineBook.ViewModels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using System.Windows;

namespace CineBook;

public partial class App : Application
{
    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _host = Host.CreateDefaultBuilder()
            .UseContentRoot(AppContext.BaseDirectory)
            .ConfigureServices(ConfigureServices)
            .Build();
        var config = _host.Services.GetRequiredService<IConfiguration>();
        if (!TryResolveApiAddress(config, out _))
        {
            MessageBox.Show("Hãy đặt CineBook__ApiBaseUrl thành địa chỉ HTTPS đầy đủ của API CineBook.", "CineBook",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            _host.Dispose();
            Shutdown();
            return;
        }
        await _host.StartAsync();

        var dev = DevOptions.Parse(e.Args);
        if (dev.ShotPath is not null) System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(new System.Diagnostics.ConsoleTraceListener());
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level = System.Diagnostics.SourceLevels.Error;
        var window = _host.Services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
        using var sessionTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await _host.Services.GetRequiredService<ApiAccountService>().RestoreDesktopSessionAsync(sessionTimeout.Token);
        _host.Services.GetRequiredService<MainViewModel>().Start(dev.Page);
        dev.ScheduleScreenshot(window);
    }

    private static void ConfigureServices(HostBuilderContext context, IServiceCollection services)
    {
        services.AddSingleton<HttpClient>(_ =>
        {
            if (!TryResolveApiAddress(context.Configuration, out var address))
                throw new InvalidOperationException("CineBook API URL is missing.");
            return new SessionHttpClient(new HttpClientHandler { AllowAutoRedirect = false }, address)
            {
                BaseAddress = address,
                Timeout = context.Configuration.GetValue<bool>("CineBook:UseSharedApi") ? TimeSpan.FromSeconds(90) : TimeSpan.FromSeconds(15)
            };
        });
        services.AddSingleton<ApiTransport>();
        services.AddSingleton<SeatLiveUpdates>();
        services.AddSingleton<ApiCatalogService>();
        services.AddSingleton<IMovieService>(provider => provider.GetRequiredService<ApiCatalogService>());
        services.AddSingleton<ICinemaService>(provider => provider.GetRequiredService<ApiCatalogService>());
        services.AddSingleton<IShowtimeService>(provider => provider.GetRequiredService<ApiCatalogService>());
        services.AddSingleton<ApiReservationService>();
        services.AddSingleton<ISeatService>(provider => provider.GetRequiredService<ApiReservationService>());
        services.AddSingleton<IBookingService>(provider => provider.GetRequiredService<ApiReservationService>());
        services.AddSingleton<ApiAccountService>();
        services.AddSingleton<IAuthService>(provider => provider.GetRequiredService<ApiAccountService>());
        services.AddSingleton<IAccountService>(provider => provider.GetRequiredService<ApiAccountService>());
        services.AddSingleton<ISocialAuthService>(provider => provider.GetRequiredService<ApiAccountService>());
        services.AddSingleton<ILocationService, WindowsLocationService>();

        // ---- Hạ tầng frontend (backend không cần đụng) ----
        services.AddSingleton<AppState>();
        services.AddSingleton<IToastService, ToastService>();
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<HeaderViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        // Mỗi trang là Transient để mỗi lần mở có state mới.
        services.AddTransient<HomeViewModel>();
        services.AddTransient<CategoriesViewModel>();
        services.AddTransient<CinemasViewModel>();
        services.AddTransient<MovieDetailViewModel>();
        services.AddTransient<AuthViewModel>();
        services.AddTransient<MyTicketsViewModel>();
        services.AddTransient<AccountViewModel>();
        services.AddTransient<BookingViewModel>();
    }

    private static bool TryResolveApiAddress(IConfiguration config, [NotNullWhen(true)] out Uri? address)
    {
        string? configured = config["CineBook:ApiBaseUrl"];
        if (string.IsNullOrWhiteSpace(configured))
            configured = config.GetValue<bool>("CineBook:UseSharedApi")
                ? config["CineBook:SharedApiBaseUrl"]
                : "https://localhost:7085/";
        if (Uri.TryCreate(configured?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment))
        {
            address = new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
            return true;
        }
        address = null;
        return false;
    }
}
