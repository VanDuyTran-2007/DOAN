using CineBook.Helpers;
using CineBook.Navigation;
using CineBook.Services;
using CineBook.Services.Interfaces;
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
    private const string DefaultSupabaseUrl = "https://rvxnmdmcmhcxjvjqstfx.supabase.co/";
    private const string DefaultSupabasePublishableKey = "sb_publishable_gjUiCKC_Gf0a-xLaLUsrVw_CIBOVckG";

    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _host = Host.CreateDefaultBuilder()
            .UseContentRoot(AppContext.BaseDirectory)
            .ConfigureServices(ConfigureServices)
            .Build();
        var config = _host.Services.GetRequiredService<IConfiguration>();
        if (!UseDirectSupabase(config) && !TryResolveApiAddress(config, out _))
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
        if (_host.Services.GetService<SupabaseAccountService>() is { } supabaseAccount)
            await supabaseAccount.RestoreSessionAsync(sessionTimeout.Token);
        else if (_host.Services.GetService<ApiAccountService>() is { } apiAccount)
            await apiAccount.RestoreDesktopSessionAsync(sessionTimeout.Token);
        _host.Services.GetRequiredService<MainViewModel>().Start(dev.Page);
        dev.ScheduleScreenshot(window);
    }

    private static bool UseDirectSupabase(IConfiguration config) =>
        !config.GetValue<bool>("CineBook:UseLocalApi") &&
        string.IsNullOrWhiteSpace(config["CineBook:ApiBaseUrl"]) &&
        !config.GetValue<bool>("CineBook:UseSharedApi");

    private static void ConfigureServices(HostBuilderContext context, IServiceCollection services)
    {
        if (UseDirectSupabase(context.Configuration))
        {
            var rawUrl = context.Configuration["CineBook:SupabaseUrl"];
            var supabaseOrigin = Uri.TryCreate(string.IsNullOrWhiteSpace(rawUrl) ? DefaultSupabaseUrl : rawUrl.Trim(),
                UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps
                ? new Uri(parsed.AbsoluteUri.TrimEnd('/') + "/")
                : new Uri(DefaultSupabaseUrl);
            var publishableKey = context.Configuration["CineBook:SupabasePublishableKey"];
            if (string.IsNullOrWhiteSpace(publishableKey)) publishableKey = DefaultSupabasePublishableKey;

            services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
            services.AddSingleton(provider => new SupabaseTransport(
                provider.GetRequiredService<HttpClient>(), supabaseOrigin, publishableKey));
            services.AddSingleton(_ => new SeatLiveUpdates());
            services.AddSingleton<SupabaseCatalogService>();
            services.AddSingleton<IMovieService>(provider => provider.GetRequiredService<SupabaseCatalogService>());
            services.AddSingleton<ICinemaService>(provider => provider.GetRequiredService<SupabaseCatalogService>());
            services.AddSingleton<IShowtimeService>(provider => provider.GetRequiredService<SupabaseCatalogService>());
            var checkoutUrl = context.Configuration["CineBook:DemoCheckoutPageUrl"];
            services.AddSingleton(provider => string.IsNullOrWhiteSpace(checkoutUrl)
                ? new SupabaseReservationService(provider.GetRequiredService<SupabaseTransport>())
                : new SupabaseReservationService(provider.GetRequiredService<SupabaseTransport>(), checkoutUrl.Trim()));
            services.AddSingleton<ISeatService>(provider => provider.GetRequiredService<SupabaseReservationService>());
            services.AddSingleton<IBookingService>(provider => provider.GetRequiredService<SupabaseReservationService>());
            services.AddSingleton<SupabaseAccountService>();
            services.AddSingleton<IAuthService>(provider => provider.GetRequiredService<SupabaseAccountService>());
            services.AddSingleton<IAccountService>(provider => provider.GetRequiredService<SupabaseAccountService>());
            services.AddSingleton<ISocialAuthService>(provider => provider.GetRequiredService<SupabaseAccountService>());
        }
        else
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
        }
        services.AddSingleton<ILocationService, WindowsLocationService>();

        // ---- Hạ tầng frontend ----
        services.AddSingleton<AppState>();
        services.AddSingleton<IToastService, ToastService>();
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<HeaderViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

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
