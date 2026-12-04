using System.Collections.ObjectModel;
using System.Windows.Threading;
using CineBook.Models;
using CineBook.Navigation;
using CineBook.Services;
using CineBook.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CineBook.ViewModels;

/// <summary>Chấm điều hướng của carousel.</summary>
public partial class HeroDot : ObservableObject
{
    public int Index { get; init; }
    [ObservableProperty] private bool _isActive;
}

/// <summary>Chip lọc theo hãng rạp (Id = null nghĩa là "Tất cả").</summary>
public partial class BrandFilter : ObservableObject
{
    public string? Id { get; init; }
    public required string Name { get; init; }
    [ObservableProperty] private bool _isSelected;
}

/// <summary>Một rạp gần người dùng và các giờ chiếu hôm nay của phim đang hiện trên banner.</summary>
public class NearbyShowtimes
{
    public required Cinema Cinema { get; init; }
    public required IReadOnlyList<Showtime> Times { get; init; }
}

public partial class HomeViewModel : ViewModelBase
{
    private readonly IMovieService _movies;
    private readonly ICinemaService _cinemas;
    private readonly ILocationService _location;
    private readonly IShowtimeService _showtimes;
    private readonly INavigationService _nav;
    private readonly IToastService _toast;
    private readonly AppState _state;
    private readonly DispatcherTimer _heroTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private IReadOnlyList<Cinema>? _nearbyCache;
    private readonly Dictionary<string, IReadOnlyList<Showtime>> _todayShowtimes = [];
    private bool _suppressCityReload;

    public HomeViewModel(IMovieService movies, ICinemaService cinemas, ILocationService location, IShowtimeService showtimes,
                         INavigationService nav, IToastService toast, AppState state)
    {
        _movies = movies; _cinemas = cinemas; _location = location; _showtimes = showtimes; _nav = nav; _toast = toast; _state = state;

        NowShowing = new SectionState<Movie>(ct => movies.GetNowShowingAsync(ct));
        Hot = new SectionState<Movie>(ct => movies.GetHotAsync(ct));
        ComingSoon = new SectionState<Movie>(ct => movies.GetComingSoonAsync(ct));
        Nearby = new SectionState<Cinema>(LoadNearbyAsync);
        HeroShowtimes = new SectionState<NearbyShowtimes>(LoadHeroShowtimesAsync);

        _heroTimer.Tick += (_, _) => NextHero();
        _state.PropertyChanged += OnStateChanged;
    }

    public SectionState<Movie> NowShowing { get; }
    public SectionState<Movie> Hot { get; }
    public SectionState<Movie> ComingSoon { get; }
    public SectionState<Cinema> Nearby { get; }
    public SectionState<NearbyShowtimes> HeroShowtimes { get; }
    public string TodayText => "Hôm nay " + DateTime.Today.ToString("dd/MM") + " · gần nhất trước";

    public ObservableCollection<Movie> HeroMovies { get; } = [];
    public ObservableCollection<HeroDot> HeroDots { get; } = [];
    public ObservableCollection<BrandFilter> BrandFilters { get; } = [];

    [ObservableProperty] private Movie? _currentHero;
    [ObservableProperty] private string _locationText = "Đang xác định vị trí...";
    private int _heroIndex;
    private readonly CancellationTokenSource _page = new();
    private GeoLocation? _deviceLocation;

    public override async Task OnNavigatedToAsync(object? parameter)
    {
        await Task.WhenAll(LoadHeroAsync(), NowShowing.LoadAsync(), Hot.LoadAsync(), ComingSoon.LoadAsync(), InitNearbyAsync());
    }

    public override void OnNavigatedFrom()
    {
        _page.Cancel();
        _heroTimer.Stop();
        _state.PropertyChanged -= OnStateChanged;
        NowShowing.Cancel(); Hot.Cancel(); ComingSoon.Cancel(); Nearby.Cancel(); HeroShowtimes.Cancel();
    }

    // ---------- Hero carousel ----------
    private async Task LoadHeroAsync()
    {
        try
        {
            var hot = await _movies.GetHotAsync(_page.Token);
            if (_page.IsCancellationRequested) return;
            foreach (var m in hot.Where(m => m.Status == MovieStatus.NowShowing).Take(10)) HeroMovies.Add(m);
            for (int i = 0; i < HeroMovies.Count; i++) HeroDots.Add(new HeroDot { Index = i });
            ShowHero(0);
            _heroTimer.Start(); // tự chuyển slide sau 6 giây
        }
        catch { /* Banner lỗi: bỏ qua, các section bên dưới vẫn có nút Thử lại */ }
    }

    private void ShowHero(int index)
    {
        if (HeroMovies.Count == 0) return;
        _heroIndex = (index % HeroMovies.Count + HeroMovies.Count) % HeroMovies.Count;
        CurrentHero = HeroMovies[_heroIndex];
        foreach (var d in HeroDots) d.IsActive = d.Index == _heroIndex;
        _ = HeroShowtimes.LoadAsync();
    }

    private void NextHero() => ShowHero(_heroIndex + 1);

    internal Movie? HeroAtOffset(int offset) => HeroMovies.Count < 2
        ? null
        : HeroMovies[(_heroIndex + offset + HeroMovies.Count) % HeroMovies.Count];

    internal void PauseHeroRotation() => _heroTimer.Stop();

    internal void ResumeHeroRotation()
    {
        if (!_page.IsCancellationRequested && HeroMovies.Count > 0) _heroTimer.Start();
    }

    internal void MoveHero(int offset)
    {
        SelectHero(_heroIndex + offset);
    }

    [RelayCommand]
    private void SelectHero(int index)
    {
        ShowHero(index);
        _heroTimer.Stop(); _heroTimer.Start(); // người dùng chủ động chọn → reset đếm 6 giây
    }

    // ---------- Rạp gần bạn ----------
    private async Task InitNearbyAsync()
    {
        try
        {
            var brands = await _cinemas.GetBrandsAsync();
            if (_page.IsCancellationRequested) return;
            BrandFilters.Add(NewFilter(null, "Tất cả", true));
            foreach (var b in brands) BrandFilters.Add(NewFilter(b.Id, b.Name, false));

            var originalCity = _state.SelectedCity;
            var preferred = _state.PreferredCity;
            var loc = preferred ?? await _location.GetCurrentLocationAsync(_page.Token);
            if (_page.IsCancellationRequested || originalCity != _state.SelectedCity) return;
            if (loc is not null)
            {
                _deviceLocation = preferred is null ? loc : null;
                _nearbyCache = null;
                _suppressCityReload = true;
                _state.SelectedCity = _location.Cities.FirstOrDefault(c => c.City == loc.City) ?? loc;
                _suppressCityReload = false;
                LocationText = preferred is null ? $"Gần vị trí hiện tại · {loc.City}" : $"Thành phố: {loc.City}";
            }
            else LocationText = $"Thành phố: {_state.SelectedCity?.City}. Bạn có thể đổi ở góc trên bên phải.";
        }
        catch (OperationCanceledException) when (_page.IsCancellationRequested) { return; }
        catch { LocationText = "Không xác định được vị trí – hãy chọn thành phố thủ công"; }
        if (!_page.IsCancellationRequested) await Task.WhenAll(Nearby.LoadAsync(), ReloadHeroShowtimesAsync());
    }

    private BrandFilter NewFilter(string? id, string name, bool selected)
    {
        var f = new BrandFilter { Id = id, Name = name, IsSelected = selected };
        f.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(BrandFilter.IsSelected) || !f.IsSelected) return;
            foreach (var other in BrandFilters) if (other != f) other.IsSelected = false;
            _ = Nearby.LoadAsync();
        };
        return f;
    }

    // Thành phố đổi ở Header → nạp lại rạp gần bạn.
    private void OnStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AppState.SelectedCity) || _suppressCityReload) return;
        _deviceLocation = null;
        _nearbyCache = null;
        LocationText = $"Thành phố: {_state.SelectedCity?.City}";
        _ = Nearby.LoadAsync();
        _ = ReloadHeroShowtimesAsync();
    }

    private async Task<IReadOnlyList<Cinema>> GetNearbyCinemasAsync(CancellationToken ct)
    {
        if (_nearbyCache is { } cached) return cached;
        var city = _deviceLocation ?? _state.SelectedCity ?? _location.Cities[0];
        var nearby = await _cinemas.GetNearbyAsync(city.Latitude, city.Longitude, 40, ct);
        if (!ct.IsCancellationRequested) _nearbyCache = nearby;
        return nearby;
    }

    private async Task<IReadOnlyList<Cinema>> LoadNearbyAsync(CancellationToken ct)
    {
        var nearby = await GetNearbyCinemasAsync(ct);
        var brandId = BrandFilters.FirstOrDefault(b => b.IsSelected)?.Id;
        return nearby.Where(c => brandId is null || c.BrandId == brandId).ToList();
    }

    // ---------- Suất gần bạn hôm nay (trên banner) ----------
    private Task ReloadHeroShowtimesAsync() => CurrentHero is null ? Task.CompletedTask : HeroShowtimes.LoadAsync();

    private async Task<IReadOnlyList<NearbyShowtimes>> LoadHeroShowtimesAsync(CancellationToken ct)
    {
        if (CurrentHero is not { } movie) return [];
        if (!_todayShowtimes.TryGetValue(movie.Id, out var today))
        {
            today = await _showtimes.GetShowtimesAsync(movie.Id, null, DateTime.Today, ct);
            _todayShowtimes[movie.Id] = today;
        }
        var nearby = await GetNearbyCinemasAsync(ct);
        var now = DateTimeOffset.Now;
        return nearby.OrderBy(c => c.DistanceKm ?? double.MaxValue)
                     .Select(c => new NearbyShowtimes
                     {
                         Cinema = c,
                         Times = today.Where(s => s.CinemaId == c.Id && s.StartTime > now).OrderBy(s => s.StartTime).Take(4).ToList()
                     })
                     .Where(x => x.Times.Count > 0).Take(3).ToList();
    }


    // ---------- Lệnh ----------
    [RelayCommand] private void OpenMovie(Movie movie) => _nav.NavigateTo<MovieDetailViewModel>(new MovieDetailArgs(movie.Id));
    [RelayCommand] private void OpenHero() { if (CurrentHero is { } m) OpenMovie(m); }

    [RelayCommand]
    private void BookMovie(Movie movie)
        => _nav.NavigateTo<MovieDetailViewModel>(new MovieDetailArgs(movie.Id) { OpenSchedule = true });

    [RelayCommand]
    private void WatchTrailer(Movie? movie)
    {
        movie ??= CurrentHero;
        if (movie is not null)
            _nav.NavigateTo<MovieDetailViewModel>(new MovieDetailArgs(movie.Id) { PlayTrailerOnOpen = true });
    }

    [RelayCommand]
    private void Remind(Movie movie)
    {
        // TODO-BACKEND: POST /api/me/reminders body {movieId} → 204. Cần đăng nhập.
        _toast.Show($"Đã bật nhắc lịch khởi chiếu \"{movie.Title}\"", ToastKind.Success);
    }

    [RelayCommand] private void BookShowtime(Showtime showtime) => _nav.NavigateTo<BookingViewModel>(new BookingArgs(showtime.Id, Step: 2));
    [RelayCommand] private Task RetryHeroShowtimes() { _todayShowtimes.Clear(); _nearbyCache = null; return HeroShowtimes.LoadAsync(); }

    [RelayCommand] private void OpenCinema(Cinema cinema) => _nav.NavigateTo<CinemasViewModel>(new CinemasArgs(cinema.Id));

    [RelayCommand] private Task RetryNowShowing() => NowShowing.LoadAsync();
    [RelayCommand] private Task RetryHot() => Hot.LoadAsync();
    [RelayCommand] private Task RetryComingSoon() => ComingSoon.LoadAsync();
    [RelayCommand] private Task RetryNearby() { _nearbyCache = null; return Nearby.LoadAsync(); }
}
