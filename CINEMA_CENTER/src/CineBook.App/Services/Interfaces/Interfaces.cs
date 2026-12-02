using CineBook.Models;

namespace CineBook.Services.Interfaces;

// ViewModel dùng các hợp đồng này. Các dịch vụ HTTP dùng chung ApiTransport và cookie phiên.

public interface IMovieService
{
    // TODO-BACKEND: GET /api/movies?status=NowShowing → List<Movie>. Lỗi: 500 (server), 408 (timeout).
    Task<IReadOnlyList<Movie>> GetNowShowingAsync(CancellationToken ct = default);
    // TODO-BACKEND: GET /api/movies?status=ComingSoon → List<Movie>
    Task<IReadOnlyList<Movie>> GetComingSoonAsync(CancellationToken ct = default);
    // TODO-BACKEND: GET /api/movies/hot → List<Movie>
    Task<IReadOnlyList<Movie>> GetHotAsync(CancellationToken ct = default);
    // TODO-BACKEND: GET /api/movies/{id} → Movie. Lỗi: 404 nếu không có.
    Task<Movie?> GetByIdAsync(string id, CancellationToken ct = default);
    // TODO-BACKEND: GET /api/movies/search?q= → List<Movie>. NOTE-DB: cần full-text index trên Title/OriginalTitle.
    Task<IReadOnlyList<Movie>> SearchAsync(string keyword, CancellationToken ct = default);
    // TODO-BACKEND: GET /api/movies?genre=&status=&format=&sort=&page=&pageSize= → PagedResult<Movie>
    Task<PagedResult<Movie>> GetByGenreAsync(MovieQuery query, CancellationToken ct = default);
    // TODO-BACKEND: GET /api/genres → List<string>
    Task<IReadOnlyList<string>> GetGenresAsync(CancellationToken ct = default);
}

public interface ICinemaService
{
    // TODO-BACKEND: GET /api/brands → List<Brand>
    Task<IReadOnlyList<Brand>> GetBrandsAsync(CancellationToken ct = default);
    // TODO-BACKEND: GET /api/cinemas?brandId=&city=&district= → List<Cinema>
    Task<IReadOnlyList<Cinema>> GetCinemasAsync(CinemaFilter filter, CancellationToken ct = default);
    // TODO-BACKEND: GET /api/cinemas/nearby?lat=&lng=&radiusKm= → List<Cinema> (đã có DistanceKm, sắp xếp tăng dần)
    // NOTE-DB: dùng Haversine hoặc kiểu geography + index không gian.
    Task<IReadOnlyList<Cinema>> GetNearbyAsync(double lat, double lng, double radiusKm, CancellationToken ct = default);
    // TODO-BACKEND: GET /api/cinemas/{id}/movies → List<Movie> (phim đang chiếu tại rạp)
    Task<IReadOnlyList<Movie>> GetMoviesAtCinemaAsync(string cinemaId, CancellationToken ct = default);
}

public interface IShowtimeService
{
    // TODO-BACKEND: GET /api/showtimes?movieId=&cinemaId=&date= → List<Showtime>
    // NOTE-DB: date là ngày theo giờ Việt Nam (UTC+7); server đổi sang khoảng UTC khi truy vấn.
    Task<IReadOnlyList<Showtime>> GetShowtimesAsync(string movieId, string? cinemaId, DateTime date, CancellationToken ct = default);
    // TODO-BACKEND: GET /api/showtimes/{id} → Showtime
    Task<Showtime?> GetByIdAsync(string showtimeId, CancellationToken ct = default);
}

public interface ISeatService
{
    // TODO-BACKEND: GET /api/showtimes/{id}/seats → SeatMap
    // NOTE-DB: trạng thái ghế = join Seats với BookingSeats và SeatHolds theo showtime.
    Task<SeatMap> GetSeatMapAsync(string showtimeId, CancellationToken ct = default);

    // Yêu cầu phiên đăng nhập. API giữ tối đa 8 ghế trong cùng giao dịch và trả 409 nếu ghế đã hết chỗ.
    Task<SeatHold> HoldSeatsAsync(string showtimeId, IReadOnlyList<string> seatIds, CancellationToken ct = default);

    // Chỉ phiên của chủ lượt giữ mới nhả được ghế.
    Task ReleaseSeatsAsync(string holdId, CancellationToken ct = default);
}

public interface IAuthService
{
    User? CurrentUser { get; }
    event EventHandler? AuthStateChanged;
    // API cấp cookie phiên sau khi xác thực. Mật khẩu được băm ở máy chủ.
    Task<AuthResult> SignInAsync(string identity, string password, CancellationToken ct = default);
    // TODO-BACKEND: POST /api/auth/sign-up body SignUpRequest → AuthResult. Lỗi: 409 email/SĐT đã tồn tại.
    // NOTE-DB: Users unique (Email), unique (Phone).
    Task<AuthResult> SignUpAsync(SignUpRequest request, CancellationToken ct = default);
    Task SignOutAsync(CancellationToken ct = default);
}

public interface IBookingService
{
    // TODO-BACKEND: GET /api/combos → List<Combo>
    Task<IReadOnlyList<Combo>> GetCombosAsync(CancellationToken ct = default);

    // API tạo đơn chờ theo lượt giữ còn hạn, tính giá ở máy chủ và trả cùng đơn khi gửi lại.
    Task<Booking> CreateBookingAsync(CreateBookingRequest request, CancellationToken ct = default);
    Task<Booking> GetBookingAsync(string bookingId, CancellationToken ct = default);
    Task<DemoCheckoutLink> CreateDemoCheckoutAsync(string bookingId, CancellationToken ct = default);

    // Xác nhận thanh toán mô phỏng khi máy chủ bật chế độ demo.
    Task<PaymentResult> ConfirmPaymentAsync(string bookingId, PaymentMethod method, CancellationToken ct = default);

    // Chỉ trả vé đã xác nhận của tài khoản đăng nhập.
    Task<IReadOnlyList<Booking>> GetMyTicketsAsync(CancellationToken ct = default);
}

public interface ILocationService
{
    // Trả null khi Windows không cung cấp vị trí trong vùng hỗ trợ. Người dùng có thể chọn thành phố thủ công.
    Task<GeoLocation?> GetCurrentLocationAsync(CancellationToken ct = default);
    IReadOnlyList<GeoLocation> Cities { get; }
}
