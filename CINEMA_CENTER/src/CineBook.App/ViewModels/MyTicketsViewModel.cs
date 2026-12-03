using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using CineBook.Models;
using CineBook.Navigation;
using CineBook.Services;
using CineBook.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CineBook.ViewModels;

/// <summary>Vé đang xem chi tiết. Rạp và phim tra thêm theo tên để có địa chỉ, logo, poster; thiếu thì vẫn hiện thông tin trên vé.</summary>
public record TicketDetail(Booking Booking, Cinema? Cinema = null, Movie? Movie = null)
{
    public string DateText => Booking.StartTime.ToString("dddd, dd/MM/yyyy", CultureInfo.GetCultureInfo("vi-VN"));
    public string TimeText => Booking.StartTime.ToString("HH:mm");
    public string EndText => Movie is { DurationMinutes: > 0 } m
        ? $"{m.DurationText} · dự kiến kết thúc {Booking.StartTime.AddMinutes(m.DurationMinutes):HH:mm}"
        : "";
    public string AddressText => Cinema?.AddressLine ?? "";
    public string SeatCountText => $"{Booking.SeatLabels.Count} ghế";
    public string StateText => Booking.StartTime > DateTimeOffset.Now ? "Sắp chiếu" : "Đã qua giờ chiếu";
}

/// <summary>Trang "Vé của tôi".</summary>
public partial class MyTicketsViewModel : ViewModelBase
{
    private readonly IBookingService _bookings;
    private readonly IAuthService _auth;
    private readonly INavigationService _nav;
    private readonly IMovieService _movies;
    private readonly ICinemaService _cinemas;

    public MyTicketsViewModel(IBookingService bookings, IAuthService auth, INavigationService nav, IMovieService movies, ICinemaService cinemas)
    {
        _bookings = bookings; _auth = auth; _nav = nav; _movies = movies; _cinemas = cinemas;
        Tickets = new SectionState<Booking>(ct => LoadAsync(ct));
    }

    public SectionState<Booking> Tickets { get; }
    public bool IsSignedIn => _auth.CurrentUser is not null;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsTicketOpen))] private TicketDetail? _selectedTicket;
    public bool IsTicketOpen => SelectedTicket is not null;

    private Task<IReadOnlyList<Booking>> LoadAsync(CancellationToken ct)
        // TODO-BACKEND: GET /api/me/bookings?status=Paid → List<Booking> (cần access token). Lỗi 401 → yêu cầu đăng nhập lại.
        => _bookings.GetMyTicketsAsync(ct);

    public override Task OnNavigatedToAsync(object? parameter) => IsSignedIn ? Tickets.LoadAsync() : Task.CompletedTask;

    public override void OnNavigatedFrom() => Tickets.Cancel();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task OpenTicket(Booking booking)
    {
        var opened = new TicketDetail(booking);
        SelectedTicket = opened;
        try
        {
            // TODO-BACKEND: trả kèm cinemaId, movieId trong Booking để khỏi tra theo tên.
            var movies = await _movies.SearchAsync(booking.MovieTitle);
            var cinemas = await _cinemas.GetCinemasAsync(new CinemaFilter());
            if (!ReferenceEquals(SelectedTicket, opened)) return; // đã đóng hoặc mở vé khác
            SelectedTicket = opened with
            {
                Movie = movies.FirstOrDefault(m => m.Title == booking.MovieTitle),
                Cinema = cinemas.FirstOrDefault(c => c.Name == booking.CinemaName),
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or CineBookApiException or OperationCanceledException or JsonException)
        {
            // Không tra được thêm: thông tin chính và mã QR vẫn hiện từ vé.
        }
    }

    [RelayCommand] private void CloseTicket() => SelectedTicket = null;
    [RelayCommand] private void SignIn() => _nav.NavigateTo<AuthViewModel>(AuthTab.SignIn);
    [RelayCommand] private Task Retry() => Tickets.LoadAsync();
    [RelayCommand] private void GoHome() => _nav.NavigateTo<HomeViewModel>();
}
