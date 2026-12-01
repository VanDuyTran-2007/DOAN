using CineBook.Helpers;
using CineBook.Navigation;
using CineBook.Services;
using CineBook.Services.Api;
using CineBook.Services.Interfaces;
using CineBook.Services.Mock;
using CineBook.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Windows;

namespace CineBook;

public partial class App : Application
{
    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices(ConfigureServices)
            .Build();
        await _host.StartAsync();

        var dev = DevOptions.Parse(e.Args);
        if (dev.ShotPath is not null) System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(new System.Diagnostics.ConsoleTraceListener());
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level = System.Diagnostics.SourceLevels.Error;
        var window = _host.Services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
        _host.Services.GetRequiredService<MainViewModel>().Start(dev.Page);
        dev.ScheduleScreenshot(window);
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Kết nối trực tiếp tới CineBook.Api (https://localhost:7085)
        services.AddSingleton(_ => ApiJson.CreateClient());
        services.AddSingleton<IMovieService, ApiMovieService>();
        services.AddSingleton<ICinemaService, ApiCinemaService>();
        services.AddSingleton<IShowtimeService, ApiShowtimeService>();
        services.AddSingleton<ISeatService, ApiSeatService>();
        services.AddSingleton<IAuthService, ApiAuthService>();
        services.AddSingleton<IBookingService, ApiBookingService>();
        services.AddSingleton<ILocationService, MockLocationService>();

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
        services.AddTransient<BookingViewModel>();
    }
}