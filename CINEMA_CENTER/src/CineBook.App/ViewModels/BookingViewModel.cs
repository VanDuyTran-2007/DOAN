using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CineBook.Models;
using CineBook.Navigation;
using CineBook.Services;
using CineBook.Services.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QRCoder;

namespace CineBook.ViewModels;

/// <summary>
/// Wizard đặt vé: ① Chọn suất → ② Chọn ghế → ③ Bắp nước → ④ Thanh toán → ⑤ Hoàn tất.
/// Mọi giá tiền hiển thị ở đây chỉ để tham khảo – WARNING-BACKEND: server tính lại tổng tiền khi tạo booking.
/// </summary>
public partial class BookingViewModel : ViewModelBase
{
    public const int MaxSeats = 8;

    private readonly IShowtimeService _showtimes;
    private readonly ISeatService _seats;
    private readonly IBookingService _bookings;
    private readonly IMovieService _movies;
    private readonly ICinemaService _cinemas;
    private readonly IAuthService _auth;
    private readonly INavigationService _nav;
    private readonly IToastService _toast;
    private readonly SeatLiveUpdates _liveUpdates;
    private CancellationTokenSource? _seatSubscription;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _seatRefresh = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly DispatcherTimer _paymentRefresh = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly CancellationTokenSource _page = new();
    private bool _refreshingSeats;
    private SeatHold? _hold;
    private bool _isActive;
    private SeatMap? _map;
    private Booking? _pendingBooking;
    private string? _checkoutUrl;
    private bool _checkingPayment;

    public BookingViewModel(IShowtimeService showtimes, ISeatService seats, IBookingService bookings, IMovieService movies,
                            ICinemaService cinemas, IAuthService auth, INavigationService nav, IToastService toast,
                            SeatLiveUpdates liveUpdates)
    {
        _showtimes = showtimes; _seats = seats; _bookings = bookings; _movies = movies; _cinemas = cinemas;
        _auth = auth; _nav = nav; _toast = toast;
        _liveUpdates = liveUpdates;
        _timer.Tick += (_, _) => OnTick();
        _seatRefresh.Tick += async (_, _) => await RefreshSeatStatusesAsync();
        _paymentRefresh.Tick += async (_, _) => await RefreshPaymentAsync();
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(IsBusy)) RefreshState(); }; // IsBusy nằm ở lớp cha

        string[] titles = ["Chọn suất", "Chọn ghế", "Bắp nước", "Thanh toán", "Hoàn tất"];
        for (int i = 0; i < titles.Length; i++) Steps.Add(new StepItem { Number = i + 1, Title = titles[i] });
        UpdateSteps();

    }

    // ---------- Dữ liệu chung ----------
    public ObservableCollection<StepItem> Steps { get; } = [];
    public ObservableCollection<ShowtimeGroup> OtherShowtimes { get; } = [];
    public ObservableCollection<SeatRowViewModel> Rows { get; } = [];
    public ObservableCollection<SeatItemViewModel> SelectedSeats { get; } = [];
    public ObservableCollection<ComboItemViewModel> Combos { get; } = [];

    [ObservableProperty] private int _currentStep = 1;
    [ObservableProperty] private Showtime? _showtime;
    [ObservableProperty] private Movie? _movie;
    [ObservableProperty] private Cinema? _cinema;
    [ObservableProperty] private string? _loadError;
    [ObservableProperty] private string? _seatWarning;
    [ObservableProperty] private string _countdownText = "";
    [ObservableProperty] private bool _isHolding;
    [ObservableProperty] private bool _isExpiredDialogOpen;
    [ObservableProperty] private Booking? _completedBooking;
    [ObservableProperty] private string? _paymentError;
    [ObservableProperty] private BitmapSource? _paymentQr;
    [ObservableProperty] private string? _paymentCode;
    [ObservableProperty] private decimal _paymentTotal;
    [ObservableProperty] private bool _isSeatMapLoading;
    [ObservableProperty] private string? _seatRefreshMessage;

    public string UserName => _auth.CurrentUser?.FullName ?? "Khách";
    public decimal SeatsTotal => SelectedSeats.Sum(s => s.Price);
    public decimal CombosTotal => Combos.Sum(c => c.LineTotal);
    private MemberTier PurchaseTier => _auth.CurrentUser?.MemberTier ?? MemberTier.Standard;
    public decimal Subtotal => SeatsTotal + CombosTotal;
    public decimal MemberDiscount => MemberPricing.DiscountAmount(Subtotal, PurchaseTier);
    public bool HasMemberDiscount => MemberDiscount > 0;
    public string MemberDiscountLabel => $"Ưu đãi {MemberPricing.DisplayName(PurchaseTier)} ({MemberPricing.DiscountPercent(PurchaseTier)}%)";
    public decimal GrandTotal => _pendingBooking?.TotalAmount ?? Subtotal - MemberDiscount;
    public string SelectedSeatsText => string.Join(", ", SelectedSeats.Select(s => s.Label));
    public bool HasSelectedSeats => SelectedSeats.Count > 0;
    public bool HasSelectedCombos => Combos.Any(c => c.Quantity > 0);
    public IEnumerable<ComboItemViewModel> ChosenCombos => Combos.Where(c => c.Quantity > 0);
    public bool CanGoBack => CurrentStep is > 1 and < 5 && !IsBusy && _pendingBooking is null;
    public bool CanGoNext => CurrentStep switch
    {
        1 => Showtime is not null,
        2 => SelectedSeats.Count > 0 && SeatWarning is null,
        3 => _hold is not null && _auth.CurrentUser is not null,
        4 => _hold is not null && _hold.ExpiresAt > DateTimeOffset.UtcNow && _auth.CurrentUser is not null && !HasPaymentQr,
        _ => false
    } && !IsBusy;
    public string NextText => CurrentStep switch
    {
        2 => "Giữ ghế & tiếp tục",
        4 when IsBusy => "Đang tạo mã QR…",
        4 => HasPaymentQr ? "Đang chờ thanh toán" : "Thử tạo mã QR lại",
        _ => "Tiếp tục"
    };
    public bool IsPayStep => CurrentStep == 4;
    public bool HasPaymentQr => PaymentQr is not null;
    public bool CanOpenCheckoutUrl => Uri.TryCreate(_checkoutUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    partial void OnPaymentQrChanged(BitmapSource? value)
    {
        OnPropertyChanged(nameof(HasPaymentQr));
        OnPropertyChanged(nameof(CanOpenCheckoutUrl));
        RefreshState();
    }

    // ---------- Khởi tạo ----------
    public override async Task OnNavigatedToAsync(object? parameter)
    {
        _isActive = true;
        _auth.AuthStateChanged += OnAuthStateChanged;
        var args = parameter as BookingArgs;
        IsBusy = true;
        try { await LoadShowtimeAsync(args?.ShowtimeId ?? ""); }
        catch (Exception ex) { LoadError = ex.Message; }
        finally { IsBusy = false; RefreshState(); }

        if (args?.SelectedSeatIds is { } selectedIds && LoadError is null)
        {
            await OpenSeatsWithSelectionAsync(selectedIds);
        }
        // Dev/QA: nhảy thẳng tới bước chỉ định.
        else if (args is { Step: >= 2 } && LoadError is null)
        {
            await GoToSeatsAsync();
            foreach (var label in (args.DevSeats ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (Rows.SelectMany(r => r.Seats).FirstOrDefault(s => s.Label == label) is { } seat) ToggleSeat(seat);
            if (args.Step >= 3 && HasSelectedSeats) { await HoldAndContinueAsync(); }
            if (args.Step >= 4 && CurrentStep == 3) await OpenPaymentStepAsync();
            RefreshState();
        }
    }

    public override void OnNavigatedFrom()
    {
        _isActive = false;
        _page.Cancel();
        _seatSubscription?.Cancel();
        _seatRefresh.Stop();
        _auth.AuthStateChanged -= OnAuthStateChanged;
        _timer.Stop();
        ReleaseHold();
    }

    private void OnAuthStateChanged(object? sender, EventArgs e)
    {
        if (_auth.CurrentUser is null && _hold is not null)
        {
            ClearHold();
            ResetSeats();
            CurrentStep = 1;
            _toast.Show("Phiên đã kết thúc. Hãy đăng nhập lại để tiếp tục đặt vé.", ToastKind.Info);
        }
        RefreshState();
    }

    private async Task LoadShowtimeAsync(string showtimeId)
    {
        // TODO-BACKEND: GET /api/showtimes/{id} → Showtime; lỗi 404 nếu suất đã qua hoặc không tồn tại.
        var st = await _showtimes.GetByIdAsync(showtimeId, _page.Token) ?? throw new InvalidOperationException("Suất chiếu không tồn tại hoặc đã kết thúc");
        Showtime = st;
        Movie = await _movies.GetByIdAsync(st.MovieId, _page.Token);
        Cinema = (await _cinemas.GetCinemasAsync(new CinemaFilter(), _page.Token)).FirstOrDefault(c => c.Id == st.CinemaId);

        // Các suất khác cùng phim, cùng rạp, cùng ngày để người dùng đổi suất ở bước ①.
        var others = await _showtimes.GetShowtimesAsync(st.MovieId, st.CinemaId, st.StartTime.Date, _page.Token);
        OtherShowtimes.Clear();
        foreach (var g in ShowtimeGroup.Build(others)) OtherShowtimes.Add(g);
        // Suất đang chọn có thể đã qua giờ nên không có trong danh sách → thêm vào để vẫn hiển thị.
        if (others.All(o => o.Id != st.Id)) OtherShowtimes.Insert(0, new ShowtimeGroup { Title = st.FormatText, Times = [st] });

        ResetSeats();
    }

    // ---------- Điều hướng wizard ----------
    [RelayCommand]
    private async Task NextAsync()
    {
        if (!CanGoNext) return;
        switch (CurrentStep)
        {
            case 1: await GoToSeatsAsync(); break;
            case 2: await HoldAndContinueAsync(); break;
            case 3: await OpenPaymentStepAsync(); break;
            case 4: await PayAsync(); break;
        }
        RefreshState();
    }

    [RelayCommand]
    private void Back()
    {
        if (!CanGoBack) return;
        CurrentStep--;
        RefreshState();
    }

    private void RefreshState()
    {
        UpdateSteps();
        foreach (var p in new[] { nameof(CanGoBack), nameof(CanGoNext), nameof(NextText), nameof(IsPayStep), nameof(SeatsTotal), nameof(CombosTotal),
                                  nameof(Subtotal), nameof(MemberDiscount), nameof(HasMemberDiscount), nameof(MemberDiscountLabel),
                                  nameof(GrandTotal), nameof(UserName), nameof(SelectedSeatsText), nameof(HasSelectedSeats), nameof(HasSelectedCombos), nameof(ChosenCombos) })
            OnPropertyChanged(p);
        NextCommand.NotifyCanExecuteChanged();
    }

    partial void OnCurrentStepChanged(int value)
    {
        _seatSubscription?.Cancel();
        if (_isActive && value == 2)
        {
            _seatRefresh.Start();
            if (Showtime is { } showtime) _ = WatchSeatsAsync(showtime.Id);
        }
        else _seatRefresh.Stop();
        RefreshState();
    }

    private async Task WatchSeatsAsync(string showtimeId)
    {
        using var subscription = CancellationTokenSource.CreateLinkedTokenSource(_page.Token);
        _seatSubscription = subscription;
        try
        {
            await _liveUpdates.WatchAsync(showtimeId, async () =>
            {
                if (!subscription.IsCancellationRequested)
                    await (await _seatRefresh.Dispatcher.InvokeAsync(RefreshSeatStatusesAsync));
            }, subscription.Token);
        }
        catch (Exception) when (subscription.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // The timer in the seat picker continues to refresh if the hub is unavailable.
            System.Diagnostics.Trace.TraceWarning("Seat hub unavailable: {0}", ex.GetType().Name);
        }
        finally
        {
            if (ReferenceEquals(_seatSubscription, subscription)) _seatSubscription = null;
        }
    }

    private void UpdateSteps()
    {
        foreach (var s in Steps) { s.IsActive = s.Number == CurrentStep; s.IsDone = s.Number < CurrentStep; }
    }

    // ---------- ① Chọn suất ----------
    [RelayCommand]
    private void SelectShowtime(Showtime st)
    {
        if (Showtime?.Id == st.Id) return;
        ReleaseHold();
        IsBusy = true;
        try { Showtime = st; ResetSeats(); }
        finally { IsBusy = false; }
    }

    // ---------- ② Chọn ghế ----------
    private void ResetSeats()
    {
        _map = null;
        Rows.Clear(); SelectedSeats.Clear(); SeatWarning = null;
        SeatRefreshMessage = null;
    }

    private async Task GoToSeatsAsync()
    {
        IsBusy = true; IsSeatMapLoading = true;
        try
        {
            CurrentStep = 2;
            if (_map is null && Showtime is not null)
            {
                // TODO-BACKEND: GET /api/showtimes/{id}/seats → SeatMap (trạng thái Available/Booked/Holding/Unavailable)
                // NOTE-DB: trạng thái ghế = join Seats với BookingSeats + SeatHolds còn hạn của suất chiếu.
                var map = await _seats.GetSeatMapAsync(Showtime.Id, _page.Token);
                if (!_isActive) return;
                _map = map;
                Rows.Clear();
                foreach (var r in _map.Rows)
                    Rows.Add(new SeatRowViewModel { Label = r.Label, Seats = r.Seats.Select(s => new SeatItemViewModel(s)).ToList(), Width = _map.TotalColumns * SeatItemViewModel.Cell });
            }
        }
        catch (OperationCanceledException) when (_page.IsCancellationRequested) { }
        catch (Exception ex) { _toast.Show("Không tải được sơ đồ ghế: " + ex.Message, ToastKind.Error); CurrentStep = 1; }
        finally { IsBusy = false; IsSeatMapLoading = false; }
    }

    private async Task OpenSeatsWithSelectionAsync(IReadOnlyList<string> selectedIds)
    {
        await GoToSeatsAsync();
        if (!_isActive || CurrentStep != 2) return;
        var available = Rows.SelectMany(row => row.Seats)
            .Where(seat => seat.Status == SeatStatus.Available)
            .ToDictionary(seat => seat.Seat.Id, StringComparer.Ordinal);
        foreach (var id in selectedIds)
            if (available.TryGetValue(id, out var seat)) ToggleSeat(seat);
        if (SelectedSeats.Count < selectedIds.Count)
            SeatRefreshMessage = "Một số ghế đã chọn không còn trống. CineBook đã giữ lại các lựa chọn còn trống.";
    }

    private void SignInToResumeSeats(string showtimeId, IReadOnlyList<string> selectedIds)
    {
        var resume = new BookingArgs(showtimeId) { SelectedSeatIds = selectedIds };
        _nav.NavigateTo<AuthViewModel>(resume, backParameter: resume);
    }

    private async Task RefreshSeatStatusesAsync()
    {
        if (!_isActive || CurrentStep != 2 || IsBusy || _hold is not null || _refreshingSeats ||
            Showtime is not { } showtime || _map is not { } previousMap) return;

        _refreshingSeats = true;
        try
        {
            var latest = await _seats.GetSeatMapAsync(showtime.Id, _page.Token);
            if (!_isActive || CurrentStep != 2 || IsBusy || _hold is not null || !ReferenceEquals(_map, previousMap))
                return;

            var statuses = latest.Rows.SelectMany(row => row.Seats).ToDictionary(seat => seat.Id, seat => seat.Status);
            var lostSelection = false;
            var statusChanged = false;
            foreach (var seat in Rows.SelectMany(row => row.Seats))
            {
                var status = statuses.GetValueOrDefault(seat.Seat.Id, SeatStatus.Unavailable);
                if (seat.Status == SeatStatus.Selected)
                {
                    if (status == SeatStatus.Available) continue;
                    lostSelection |= SelectedSeats.Remove(seat);
                }
                if (seat.Status != status)
                {
                    seat.Status = status;
                    statusChanged = true;
                }
            }
            SeatRefreshMessage = lostSelection
                ? "Một số ghế đã chọn vừa được người khác giữ hoặc đặt. Hãy chọn lại."
                : null;
            if (statusChanged) SeatWarning = FindLoneSeatWarning();
            if (statusChanged || lostSelection) RefreshState();
        }
        catch (OperationCanceledException) when (_page.IsCancellationRequested) { }
        catch (Exception ex) when (ex is CineBookApiException or System.Net.Http.HttpRequestException or
            System.Text.Json.JsonException or OperationCanceledException)
        {
            if (_isActive && CurrentStep == 2)
                SeatRefreshMessage = "Chưa cập nhật được sơ đồ ghế. CineBook sẽ thử lại.";
        }
        finally { _refreshingSeats = false; }
    }

    [RelayCommand]
    private void ToggleSeat(SeatItemViewModel seat)
    {
        if (!seat.IsInteractive || IsBusy || CurrentStep != 2) return;
        SeatRefreshMessage = null;

        if (seat.Status == SeatStatus.Selected)
        {
            seat.Status = SeatStatus.Available;
            SelectedSeats.Remove(seat);
        }
        else
        {
            // WARNING-BACKEND: giới hạn tối đa 8 ghế/lần phải kiểm tra lại ở server.
            if (SelectedSeats.Count >= MaxSeats) { _toast.Show($"Chỉ được chọn tối đa {MaxSeats} ghế mỗi lần", ToastKind.Error); return; }
            seat.Status = SeatStatus.Selected;
            SelectedSeats.Add(seat);
        }
        SeatWarning = FindLoneSeatWarning();
        RefreshState();
    }

    /// <summary>
    /// Rule "không để trống lẻ 1 ghế": nếu một ghế trống nằm kẹp giữa 2 ghế đã bị chiếm (đã đặt / đang giữ / đang chọn)
    /// và ít nhất 1 trong 2 ghế đó là ghế mình vừa chọn → cảnh báo.
    /// WARNING-BACKEND: rule này BẮT BUỘC kiểm tra lại ở server khi giữ ghế (client có thể bị bỏ qua).
    /// </summary>
    private string? FindLoneSeatWarning()
    {
        static bool Occupied(SeatItemViewModel s) => s.Status is SeatStatus.Booked or SeatStatus.Holding or SeatStatus.Selected or SeatStatus.Unavailable;
        foreach (var row in Rows)
        {
            var seats = row.Seats.OrderBy(s => s.Seat.GridColumn).ToList();
            for (int i = 1; i < seats.Count - 1; i++)
            {
                var (prev, cur, next) = (seats[i - 1], seats[i], seats[i + 1]);
                // Chỉ tính khi 3 ghế nằm liền nhau (không bị lối đi chen giữa).
                bool contiguous = prev.Seat.GridColumn + prev.Seat.ColumnSpan == cur.Seat.GridColumn
                               && cur.Seat.GridColumn + cur.Seat.ColumnSpan == next.Seat.GridColumn;
                if (!contiguous || cur.Status != SeatStatus.Available) continue;
                if (Occupied(prev) && Occupied(next) && (prev.Status == SeatStatus.Selected || next.Status == SeatStatus.Selected))
                    return $"Không để trống 1 ghế lẻ ({cur.Label}) giữa các ghế đã chọn/đã đặt. Vui lòng chọn lại.";
            }
        }
        return null;
    }

    private async Task HoldAndContinueAsync()
    {
        if (Showtime is not { } showtime) return;
        var selectedIds = SelectedSeats.Select(s => s.Seat.Id).ToArray();
        if (_auth.CurrentUser is null)
        {
            _toast.Show("Hãy đăng nhập để giữ ghế.", ToastKind.Error);
            SignInToResumeSeats(showtime.Id, selectedIds);
            return;
        }

        IsBusy = true;
        try
        {
            if (_hold is { } previous)
            {
                await _seats.ReleaseSeatsAsync(previous.HoldId);
                ClearHold();
            }
            var hold = await _seats.HoldSeatsAsync(showtime.Id, selectedIds);
            if (!_isActive)
            {
                await ReleaseInBackgroundAsync(hold.HoldId);
                return;
            }

            _hold = hold;
            IsHolding = true;
            _timer.Start();
            OnTick();
            if (Combos.Count == 0) await LoadCombosAsync();
            if (_isActive && _hold is not null) CurrentStep = 3;
        }
        catch (CineBookApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            if (!_isActive) return;
            _toast.Show(ex.Message, ToastKind.Error);
            ResetSeats();
            await OpenSeatsWithSelectionAsync(selectedIds);
        }
        catch (CineBookApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            if (_isActive) SignInToResumeSeats(showtime.Id, selectedIds);
        }
        catch (Exception ex)
        {
            ReleaseHold();
            if (_isActive) _toast.Show("Không giữ được ghế: " + ex.Message, ToastKind.Error);
        }
        finally { IsBusy = false; }
    }

    private void ReleaseHold()
    {
        var id = _hold?.HoldId;
        ClearHold();
        if (id is not null) _ = ReleaseInBackgroundAsync(id);
    }

    private async Task ReleaseInBackgroundAsync(string id)
    {
        try { await _seats.ReleaseSeatsAsync(id); }
        catch (Exception ex) when (ex is CineBookApiException or System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            // The reservation expires on the server even if the client disconnects.
        }
    }

    private void ClearHold()
    {
        _timer.Stop();
        _paymentRefresh.Stop();
        IsHolding = false;
        CountdownText = "";
        _hold = null;
        _pendingBooking = null;
        _checkoutUrl = null;
        PaymentQr = null;
        PaymentCode = null;
    }

    // ---------- Đồng hồ giữ ghế ----------
    private void OnTick()
    {
        if (_hold is null) return;
        var left = _hold.ExpiresAt - DateTimeOffset.UtcNow;
        if (left <= TimeSpan.Zero)
        {
            if (HasPaymentQr || (CurrentStep == 4 && IsBusy))
            {
                CountdownText = "00:00";
                _timer.Stop();
                RefreshState();
                return;
            }
            // Hết giờ: nhả ghế, hiện dialog, quay về bước ①.
            ReleaseHold();
            IsExpiredDialogOpen = true;
            return;
        }
        CountdownText = $"{(int)left.TotalMinutes:00}:{left.Seconds:00}";
    }

    [RelayCommand]
    private void ConfirmExpired()
    {
        IsExpiredDialogOpen = false;
        ResetSeats();
        foreach (var c in Combos) c.Quantity = 0;
        CurrentStep = 1;
        RefreshState();
    }

    // ---------- ③ Bắp nước ----------
    private async Task LoadCombosAsync()
    {
        // TODO-BACKEND: GET /api/combos?cinemaId= → List<Combo> (menu có thể khác nhau giữa các rạp/hãng)
        foreach (var c in await _bookings.GetCombosAsync())
        {
            var vm = new ComboItemViewModel(c);
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ComboItemViewModel.Quantity)) RefreshState(); };
            Combos.Add(vm);
        }
    }

    [RelayCommand] private void IncreaseCombo(ComboItemViewModel c) { if (c.Quantity < 10) c.Quantity++; }
    [RelayCommand] private void DecreaseCombo(ComboItemViewModel c) { if (c.Quantity > 0) c.Quantity--; }

    // ---------- ④ Thanh toán ----------
    private Task OpenPaymentStepAsync()
    {
        CurrentStep = 4;
        return PayAsync();
    }

    private async Task PayAsync()
    {
        if (Showtime is null || _hold is not { } hold) return;
        IsBusy = true; PaymentError = null;
        try
        {
            var booking = _pendingBooking ?? await _bookings.CreateBookingAsync(new CreateBookingRequest(
                Showtime.Id, hold.HoldId, SelectedSeats.Select(s => s.Seat.Id).ToList(),
                Combos.Where(c => c.Quantity > 0).ToDictionary(c => c.Combo.Id, c => c.Quantity)), _page.Token);
            if (!_isActive || _hold != hold) return;
            _pendingBooking = booking;
            if (ApplyPaymentStatus(booking)) return;
            var checkout = await _bookings.CreateDemoCheckoutAsync(booking.Id, _page.Token);
            if (!_isActive || _pendingBooking?.Id != booking.Id) return;
            var png = PngByteQRCodeHelper.GetQRCode(checkout.Path, QRCodeGenerator.ECCLevel.M, 6);
            using var image = new MemoryStream(png);
            var qr = new BitmapImage();
            qr.BeginInit();
            qr.CacheOption = BitmapCacheOption.OnLoad;
            qr.StreamSource = image;
            qr.EndInit();
            qr.Freeze();
            _checkoutUrl = checkout.Path;
            PaymentCode = checkout.Code;
            PaymentTotal = checkout.TotalAmount;
            PaymentQr = qr;
            _paymentRefresh.Start();
        }
        catch (CineBookApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            if (_isActive) _nav.NavigateTo<AuthViewModel>(AuthTab.SignIn);
        }
        catch (CineBookApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            if (!_isActive) return;
            if (_pendingBooking is not null)
            {
                PaymentError = ex.Message;
                return;
            }
            _toast.Show(ex.Message, ToastKind.Error);
            ReleaseHold();
            ResetSeats();
            await GoToSeatsAsync();
        }
        catch (OperationCanceledException) when (_page.IsCancellationRequested) { }
        catch (Exception ex) { if (_isActive) PaymentError = "Không tạo được mã QR. " + ex.Message; }
        finally
        {
            IsBusy = false;
            if (!HasPaymentQr) OnTick();
        }
    }

    private async Task RefreshPaymentAsync()
    {
        if (!_isActive || _checkingPayment || IsBusy || _pendingBooking is not { } pending) return;
        _checkingPayment = true;
        try
        {
            var booking = await _bookings.GetBookingAsync(pending.Id, _page.Token);
            if (_isActive && _pendingBooking?.Id == pending.Id)
                ApplyPaymentStatus(booking);
        }
        catch (OperationCanceledException) when (_page.IsCancellationRequested) { }
        catch (CineBookApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            if (_isActive) _nav.NavigateTo<AuthViewModel>(AuthTab.SignIn);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or CineBookApiException)
        {
            if (_isActive && HasPaymentQr) PaymentError = "Đang kết nối lại để kiểm tra trạng thái đơn.";
        }
        finally { _checkingPayment = false; }
    }

    private bool ApplyPaymentStatus(Booking booking)
    {
        if (booking.Status == BookingStatus.Pending)
        {
            if (HasPaymentQr) PaymentError = null;
            return false;
        }
        ClearHold();
        PaymentError = null;
        if (booking.Status == BookingStatus.Paid)
        {
            CompletedBooking = booking;
            CurrentStep = 5;
            _toast.Show("Đã xác nhận đơn đặt vé thử nghiệm.", ToastKind.Success);
        }
        else
        {
            IsExpiredDialogOpen = true;
        }
        RefreshState();
        return true;
    }

    [RelayCommand]
    private void OpenDemoCheckout()
    {
        if (!CanOpenCheckoutUrl || _checkoutUrl is not { } url) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { PaymentError = "Không mở được trình duyệt. Hãy quét mã QR."; }
    }

    [RelayCommand]
    private async Task ConfirmDemoPaymentAsync()
    {
        if (IsBusy || _pendingBooking is not { } pending) return;
        IsBusy = true; PaymentError = null;
        try
        {
            var result = await _bookings.ConfirmPaymentAsync(pending.Id, PaymentMethod.Momo, _page.Token);
            if (!_isActive || _pendingBooking?.Id != pending.Id) return;
            if (result.Success && result.Booking is { } paid)
                ApplyPaymentStatus(paid);
            else
                PaymentError = result.Error ?? "Không thể xác nhận thanh toán.";
        }
        catch (CineBookApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            if (_isActive) _nav.NavigateTo<AuthViewModel>(AuthTab.SignIn);
        }
        catch (OperationCanceledException) when (_page.IsCancellationRequested) { }
        catch (Exception ex) { if (_isActive) PaymentError = ex.Message; }
        finally { IsBusy = false; RefreshState(); }
    }

    [RelayCommand]
    private Task RenewDemoCheckoutAsync() =>
        !IsBusy && _hold is { } hold && hold.ExpiresAt > DateTimeOffset.UtcNow ? PayAsync() : Task.CompletedTask;

    // ---------- ⑤ Hoàn tất ----------
    [RelayCommand] private void GoHome() => _nav.NavigateTo<HomeViewModel>();
    [RelayCommand] private void GoMyTickets() => _nav.NavigateTo<MyTicketsViewModel>();
    [RelayCommand] private void CloseToMovie() { if (_nav.CanGoBack) _nav.GoBack(); else _nav.NavigateTo<HomeViewModel>(); }
}
