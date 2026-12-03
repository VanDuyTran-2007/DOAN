using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CineBook.Models;
using CineBook.Services.Interfaces;

namespace CineBook.Services.Api;

internal static class ApiJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
        return new HttpClient(handler)
        {
            BaseAddress = new Uri("https://localhost:7085/"),
            Timeout = TimeSpan.FromSeconds(15)
        };
    }
}

public sealed class ApiMovieService(HttpClient http) : IMovieService
{
    public async Task<IReadOnlyList<Movie>> GetNowShowingAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Movie>>("api/movies/now-showing", ApiJson.Options, ct) ?? [];

    public async Task<IReadOnlyList<Movie>> GetComingSoonAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Movie>>("api/movies/coming-soon", ApiJson.Options, ct) ?? [];

    public async Task<IReadOnlyList<Movie>> GetHotAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Movie>>("api/movies/hot", ApiJson.Options, ct) ?? [];

    public async Task<Movie?> GetByIdAsync(string id, CancellationToken ct = default)
    {
        var res = await http.GetAsync($"api/movies/{Uri.EscapeDataString(id)}", ct);
        if (!res.IsSuccessStatusCode) return null;
        return await res.Content.ReadFromJsonAsync<Movie>(ApiJson.Options, ct);
    }

    public async Task<IReadOnlyList<Movie>> SearchAsync(string keyword, CancellationToken ct = default)
    {
        var all = await http.GetFromJsonAsync<List<Movie>>("api/movies", ApiJson.Options, ct) ?? [];
        if (string.IsNullOrWhiteSpace(keyword)) return all;
        var q = keyword.Trim();
        return all.Where(m =>
            m.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            m.OriginalTitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            m.Director.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            m.Cast.Any(c => c.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    public async Task<PagedResult<Movie>> GetByGenreAsync(MovieQuery query, CancellationToken ct = default)
    {
        var all = await http.GetFromJsonAsync<List<Movie>>("api/movies", ApiJson.Options, ct) ?? [];
        IEnumerable<Movie> filtered = all;

        if (!string.IsNullOrWhiteSpace(query.Genre))
            filtered = filtered.Where(m => m.Genres.Contains(query.Genre, StringComparer.OrdinalIgnoreCase));

        if (query.Status is not null)
            filtered = filtered.Where(m => m.Status == query.Status);

        filtered = query.Sort == MovieSort.Rating
            ? filtered.OrderByDescending(m => m.Rating)
            : filtered.OrderByDescending(m => m.ReleaseDate);

        var list = filtered.ToList();
        var items = list.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToList();
        return new PagedResult<Movie>(items, list.Count, query.Page, query.PageSize);
    }

    public async Task<IReadOnlyList<string>> GetGenresAsync(CancellationToken ct = default)
    {
        var all = await http.GetFromJsonAsync<List<Movie>>("api/movies", ApiJson.Options, ct) ?? [];
        return all.SelectMany(m => m.Genres).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList();
    }
}

public sealed class ApiCinemaService(HttpClient http) : ICinemaService
{
    public async Task<IReadOnlyList<Brand>> GetBrandsAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Brand>>("api/brands", ApiJson.Options, ct) ?? [];

    public async Task<IReadOnlyList<Cinema>> GetCinemasAsync(CinemaFilter filter, CancellationToken ct = default)
    {
        var cinemas = await http.GetFromJsonAsync<List<Cinema>>("api/cinemas", ApiJson.Options, ct) ?? [];
        IEnumerable<Cinema> q = cinemas;

        if (!string.IsNullOrWhiteSpace(filter.BrandId))
            q = q.Where(c => c.BrandId.Equals(filter.BrandId, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(filter.City))
            q = q.Where(c => c.City.Equals(filter.City, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(filter.District))
            q = q.Where(c => c.District.Equals(filter.District, StringComparison.OrdinalIgnoreCase));

        return q.ToList();
    }

    public async Task<IReadOnlyList<Cinema>> GetNearbyAsync(double lat, double lng, double radiusKm, CancellationToken ct = default)
    {
        var cinemas = await http.GetFromJsonAsync<List<Cinema>>("api/cinemas", ApiJson.Options, ct) ?? [];
        foreach (var c in cinemas)
            c.DistanceKm = HaversineKm(lat, lng, c.Latitude, c.Longitude);

        return cinemas
            .Where(c => c.DistanceKm <= radiusKm)
            .OrderBy(c => c.DistanceKm)
            .ToList();
    }

    public async Task<IReadOnlyList<Movie>> GetMoviesAtCinemaAsync(string cinemaId, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Movie>>($"api/cinemas/{Uri.EscapeDataString(cinemaId)}/movies", ApiJson.Options, ct) ?? [];

    private static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double R = 6371.0;
        var dLat = (lat2 - lat1) * Math.PI / 180.0;
        var dLon = (lon2 - lon1) * Math.PI / 180.0;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0) *
                Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return R * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }
}

public sealed class ApiShowtimeService(HttpClient http) : IShowtimeService
{
    public async Task<IReadOnlyList<Showtime>> GetShowtimesAsync(string movieId, string? cinemaId, DateTime date, CancellationToken ct = default)
    {
        var url = $"api/showtimes?movieId={Uri.EscapeDataString(movieId)}&date={date:yyyy-MM-dd}";
        if (!string.IsNullOrWhiteSpace(cinemaId))
            url += $"&cinemaId={Uri.EscapeDataString(cinemaId)}";

        return await http.GetFromJsonAsync<List<Showtime>>(url, ApiJson.Options, ct) ?? [];
    }

    public async Task<Showtime?> GetByIdAsync(string showtimeId, CancellationToken ct = default)
    {
        var res = await http.GetAsync($"api/showtimes/{Uri.EscapeDataString(showtimeId)}", ct);
        if (!res.IsSuccessStatusCode) return null;
        return await res.Content.ReadFromJsonAsync<Showtime>(ApiJson.Options, ct);
    }
}

public sealed class ApiSeatService(HttpClient http, IAuthService auth) : ISeatService
{
    public async Task<SeatMap> GetSeatMapAsync(string showtimeId, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<SeatMap>($"api/showtimes/{Uri.EscapeDataString(showtimeId)}/seats", ApiJson.Options, ct)
        ?? new SeatMap { ShowtimeId = showtimeId, AuditoriumName = "Phòng 1", TotalColumns = 15, Rows = [] };

    public async Task<SeatHold> HoldSeatsAsync(string showtimeId, IReadOnlyList<string> seatIds, CancellationToken ct = default)
    {
        var payload = new { UserId = auth.CurrentUser?.Id, SeatIds = seatIds };
        var res = await http.PostAsJsonAsync($"api/showtimes/{Uri.EscapeDataString(showtimeId)}/holds", payload, ApiJson.Options, ct);
        if (!res.IsSuccessStatusCode)
        {
            var err = await res.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(err) ? "Không thể giữ ghế." : err.Trim('"'));
        }
        return (await res.Content.ReadFromJsonAsync<SeatHold>(ApiJson.Options, ct))!;
    }

    public async Task ReleaseSeatsAsync(string holdId, CancellationToken ct = default) =>
        await http.DeleteAsync($"api/holds/{Uri.EscapeDataString(holdId)}", ct);
}

public sealed class ApiAuthService(HttpClient http) : IAuthService
{
    public User? CurrentUser { get; private set; }
    public event EventHandler? AuthStateChanged;

    public async Task<AuthResult> SignInAsync(string identity, string password, CancellationToken ct = default)
    {
        var res = await http.PostAsJsonAsync("api/auth/sign-in", new { Identity = identity, Password = password }, ApiJson.Options, ct);
        var result = await res.Content.ReadFromJsonAsync<AuthResult>(ApiJson.Options, ct)
                     ?? new AuthResult(false, "Lỗi phản hồi từ máy chủ", null);

        if (result.Success && result.User is not null)
        {
            CurrentUser = result.User;
            AuthStateChanged?.Invoke(this, EventArgs.Empty);
        }
        return result;
    }

    public async Task<AuthResult> SignUpAsync(SignUpRequest request, CancellationToken ct = default)
    {
        var res = await http.PostAsJsonAsync("api/auth/sign-up", request, ApiJson.Options, ct);
        var result = await res.Content.ReadFromJsonAsync<AuthResult>(ApiJson.Options, ct)
                     ?? new AuthResult(false, "Lỗi phản hồi từ máy chủ", null);

        if (result.Success && result.User is not null)
        {
            CurrentUser = result.User;
            AuthStateChanged?.Invoke(this, EventArgs.Empty);
        }
        return result;
    }

    public Task SignOutAsync(CancellationToken ct = default)
    {
        CurrentUser = null;
        AuthStateChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }
}

public sealed class ApiBookingService(HttpClient http, IAuthService auth) : IBookingService
{
    private readonly List<string> _sessionBookingIds = [];

    public async Task<IReadOnlyList<Combo>> GetCombosAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Combo>>("api/combos", ApiJson.Options, ct) ?? [];

    public async Task<Booking> CreateBookingAsync(CreateBookingRequest request, CancellationToken ct = default)
    {
        var payload = new
        {
            UserId = auth.CurrentUser?.Id,
            request.ShowtimeId,
            request.HoldId,
            request.SeatIds,
            request.Combos
        };
        var res = await http.PostAsJsonAsync("api/bookings", payload, ApiJson.Options, ct);
        if (!res.IsSuccessStatusCode)
        {
            var err = await res.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(err) ? "Tạo đơn đặt vé thất bại." : err.Trim('"'));
        }
        var booking = (await res.Content.ReadFromJsonAsync<Booking>(ApiJson.Options, ct))!;
        _sessionBookingIds.Add(booking.Id);
        return booking;
    }

    public async Task<Booking?> GetBookingAsync(string bookingId, CancellationToken ct = default)
    {
        var id = Uri.EscapeDataString(bookingId);
        var res = await http.GetAsync($"api/bookings/{id}", ct);
        if (!res.IsSuccessStatusCode) return null;
        return await res.Content.ReadFromJsonAsync<Booking>(ApiJson.Options, ct);
    }

    public async Task<DemoCheckoutLink> CreateDemoCheckoutAsync(string bookingId, CancellationToken ct = default)
    {
        var id = Uri.EscapeDataString(bookingId);
        var res = await http.PostAsync($"api/bookings/{id}/demo-checkout", null, ct);
        if (!res.IsSuccessStatusCode)
        {
            var err = await res.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(err) ? "Không thể khởi tạo phiên thanh toán demo." : err.Trim('"'));
        }
        return (await res.Content.ReadFromJsonAsync<DemoCheckoutLink>(ApiJson.Options, ct))!;
    }

    public async Task<PaymentResult> ConfirmPaymentAsync(string bookingId, PaymentMethod method, CancellationToken ct = default)
    {
        var id = Uri.EscapeDataString(bookingId);
        var res = await http.PostAsJsonAsync($"api/bookings/{id}/pay", new { Method = method.ToString() }, ApiJson.Options, ct);
        return await res.Content.ReadFromJsonAsync<PaymentResult>(ApiJson.Options, ct)
               ?? new PaymentResult(false, "Thanh toán thất bại", null);
    }

    public async Task<IReadOnlyList<Booking>> GetMyTicketsAsync(CancellationToken ct = default)
    {
        var userId = Uri.EscapeDataString(auth.CurrentUser?.Id ?? "");
        var ids = Uri.EscapeDataString(string.Join(",", _sessionBookingIds));
        var url = $"api/me/bookings?userId={userId}&ids={ids}";
        return await http.GetFromJsonAsync<List<Booking>>(url, ApiJson.Options, ct) ?? [];
    }
}