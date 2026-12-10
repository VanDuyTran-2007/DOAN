using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CineBook.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace CineBook.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class BookingTests(ApiFixture api)
{
    private sealed record SeatInfo(string Id, string Row, int Number, string Type, string Status, decimal Price);

    private static string Path(string showtimeId) => Uri.EscapeDataString(showtimeId);

    private async Task<(string ShowtimeId, decimal BasePrice, List<SeatInfo> Seats)> FreshShowtimeAsync(HttpClient client)
    {
        var showtime = api.NextShowtime();
        var id = showtime.GetProperty("id").GetString()!;
        return (id, showtime.GetProperty("basePrice").GetDecimal(), await SeatsAsync(client, id));
    }

    private static async Task<List<SeatInfo>> SeatsAsync(HttpClient client, string showtimeId)
    {
        var map = await client.GetFromJsonAsync<JsonElement>($"/api/showtimes/{Path(showtimeId)}/seats");
        return map.GetProperty("rows").EnumerateArray().SelectMany(r => r.GetProperty("seats").EnumerateArray())
            .Select(s => new SeatInfo(s.GetProperty("id").GetString()!, s.GetProperty("row").GetString()!, s.GetProperty("number").GetInt32(),
                s.GetProperty("type").GetString()!, s.GetProperty("status").GetString()!, s.GetProperty("price").GetDecimal()))
            .ToList();
    }

    private static Task<HttpResponseMessage> HoldAsync(HttpClient client, string showtimeId, params string[] seatIds) =>
        client.PostAsJsonAsync($"/api/showtimes/{Path(showtimeId)}/holds", new { SeatIds = seatIds });

    private static async Task<string> HoldOkAsync(HttpClient client, string showtimeId, params string[] seatIds)
    {
        var response = await HoldAsync(client, showtimeId, seatIds);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("holdId").GetString()!;
    }

    private static Task<HttpResponseMessage> CreateBookingAsync(HttpClient client, string showtimeId, string holdId,
        string[] seatIds, Dictionary<string, int>? combos = null) =>
        client.PostAsJsonAsync("/api/bookings", new { ShowtimeId = showtimeId, HoldId = holdId, SeatIds = seatIds, Combos = combos });

    private static SeatInfo Seat(List<SeatInfo> seats, string label) => seats.Single(s => s.Row + s.Number == label);

    [Fact(DisplayName = "TC40 Sơ đồ ghế: 10 hàng A–J, VIP F–H, ghế đôi hàng J, giá đúng theo loại ghế")]
    public async Task SeatMapLayoutAndPrices()
    {
        using var client = api.CreateClient();
        var (_, basePrice, seats) = await FreshShowtimeAsync(client);

        Assert.Equal("ABCDEFGHIJ", string.Concat(seats.Select(s => s.Row).Distinct()));
        Assert.All(seats, s => Assert.Equal("Available", s.Status));
        Assert.Equal(seats.Count, seats.Select(s => s.Id).Distinct().Count());
        foreach (var seat in seats)
        {
            var (type, price) = seat.Row switch
            {
                "J" => ("Couple", basePrice * 2 + 10_000),
                "F" or "G" or "H" => ("Vip", basePrice + 25_000),
                _ => ("Standard", basePrice)
            };
            Assert.Equal(type, seat.Type);
            Assert.Equal(price, seat.Price);
        }
    }

    [Theory(DisplayName = "TC41 Giữ 0 ghế, quá 8 ghế hoặc ghế trùng trả 422")]
    [InlineData(0, false)]
    [InlineData(9, false)]
    [InlineData(2, true)]
    public async Task HoldRejectsBadSelection(int count, bool duplicate)
    {
        var (client, _, _, _) = await api.SignUpAsync();
        var (showtimeId, _, seats) = await FreshShowtimeAsync(client);
        var ids = duplicate ? [seats[0].Id, seats[0].Id] : seats.Take(count).Select(s => s.Id).ToArray();
        Assert.Equal((HttpStatusCode)422, (await HoldAsync(client, showtimeId, ids)).StatusCode);
    }

    [Fact(DisplayName = "TC42 Giữ ghế của phòng chiếu khác trả 422")]
    public async Task HoldRejectsSeatFromOtherRoom()
    {
        var (client, _, _, _) = await api.SignUpAsync();
        var (showtimeId, _, seats) = await FreshShowtimeAsync(client);
        var foreign = seats[0].Id.Contains("-r1-") ? seats[0].Id.Replace("-r1-", "-r2-") : seats[0].Id.Replace("-r2-", "-r1-").Replace("-r3-", "-r1-");
        Assert.Equal((HttpStatusCode)422, (await HoldAsync(client, showtimeId, foreign)).StatusCode);
    }

    [Fact(DisplayName = "TC43 Chọn ghế để trống một ghế lẻ ở giữa trả 422")]
    public async Task HoldRejectsSingleGap()
    {
        var (client, _, _, _) = await api.SignUpAsync();
        var (showtimeId, _, seats) = await FreshShowtimeAsync(client);
        var response = await HoldAsync(client, showtimeId, Seat(seats, "C2").Id, Seat(seats, "C4").Id);
        Assert.Equal((HttpStatusCode)422, response.StatusCode);
        Assert.Contains("C3", await response.Content.ReadAsStringAsync());
    }

    [Fact(DisplayName = "TC44 Ghế đang được người khác giữ: hiện Holding và không giữ được nữa (409)")]
    public async Task HeldSeatIsBlocked()
    {
        var (first, _, _, _) = await api.SignUpAsync();
        var (second, _, _, _) = await api.SignUpAsync();
        var (showtimeId, _, seats) = await FreshShowtimeAsync(first);
        var seat = Seat(seats, "E5");
        await HoldOkAsync(first, showtimeId, seat.Id);

        Assert.Equal("Holding", Seat(await SeatsAsync(second, showtimeId), "E5").Status);
        Assert.Equal(HttpStatusCode.Conflict, (await HoldAsync(second, showtimeId, seat.Id)).StatusCode);
    }

    [Fact(DisplayName = "TC45 Hai người giữ cùng ghế cùng lúc: chỉ một người thành công")]
    public async Task ConcurrentHolds()
    {
        var users = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => api.SignUpAsync()));
        var (showtimeId, _, seats) = await FreshShowtimeAsync(users[0].Client);
        var ids = new[] { Seat(seats, "D6").Id, Seat(seats, "D7").Id };
        var results = await Task.WhenAll(users.Select(u => HoldAsync(u.Client, showtimeId, ids)));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
    }

    [Fact(DisplayName = "TC46 Hủy giữ ghế: người khác hủy không có tác dụng, chủ hủy thì ghế trống lại")]
    public async Task ReleaseHold()
    {
        var (owner, _, _, _) = await api.SignUpAsync();
        var (other, _, _, _) = await api.SignUpAsync();
        var (showtimeId, _, seats) = await FreshShowtimeAsync(owner);
        var seat = Seat(seats, "B3");
        var holdId = await HoldOkAsync(owner, showtimeId, seat.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await other.DeleteAsync($"/api/holds/{holdId}")).StatusCode);
        Assert.Equal("Holding", Seat(await SeatsAsync(owner, showtimeId), "B3").Status);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/holds/{holdId}")).StatusCode);
        Assert.Equal("Available", Seat(await SeatsAsync(owner, showtimeId), "B3").Status);
    }

    [Fact(DisplayName = "TC47 Luồng đặt vé đầy đủ: giữ ghế → tạo đơn → thanh toán → vé của tôi")]
    public async Task FullBookingFlow()
    {
        var (client, _, _, _) = await api.SignUpAsync();
        var (showtimeId, _, seats) = await FreshShowtimeAsync(client);
        var chosen = new[] { Seat(seats, "G7"), Seat(seats, "G9") };
        var ids = chosen.Select(s => s.Id).ToArray();
        var holdId = await HoldOkAsync(client, showtimeId, ids);
        var combos = new Dictionary<string, int> { ["cb1"] = 2, ["cb4"] = 1 };

        var created = await CreateBookingAsync(client, showtimeId, holdId, ids, combos);
        Assert.True(created.StatusCode == HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        var booking = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Pending", booking.GetProperty("status").GetString());
        Assert.Equal(chosen.Sum(s => s.Price) + 2 * 79_000 + 39_000, booking.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(["G7", "G9"], booking.GetProperty("seatLabels").EnumerateArray().Select(l => l.GetString()));
        var bookingId = booking.GetProperty("id").GetString()!;

        // Gửi lại cùng yêu cầu (mạng chập chờn) không tạo đơn mới.
        var again = await (await CreateBookingAsync(client, showtimeId, holdId, ids, combos)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(bookingId, again.GetProperty("id").GetString());

        Assert.Equal((HttpStatusCode)422,
            (await client.PostAsJsonAsync($"/api/bookings/{bookingId}/pay", new { Method = "Bitcoin" })).StatusCode);
        var paid = await client.PostAsJsonAsync($"/api/bookings/{bookingId}/pay", new { Method = "Momo" });
        Assert.True(paid.StatusCode == HttpStatusCode.OK, await paid.Content.ReadAsStringAsync());
        Assert.Equal("Paid", (await client.GetFromJsonAsync<JsonElement>($"/api/bookings/{bookingId}")).GetProperty("status").GetString());

        // Thanh toán lại không lỗi và không đổi trạng thái.
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/bookings/{bookingId}/pay", new { Method = "Momo" })).StatusCode);

        var map = await SeatsAsync(client, showtimeId);
        Assert.Equal("Booked", Seat(map, "G7").Status);
        Assert.Equal("Booked", Seat(map, "G9").Status);
        Assert.Equal("Available", Seat(map, "G8").Status);

        var tickets = (await client.GetFromJsonAsync<JsonElement[]>("/api/me/bookings"))!;
        var ticket = Assert.Single(tickets);
        Assert.Equal(booking.GetProperty("code").GetString(), ticket.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(ticket.GetProperty("movieTitle").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(ticket.GetProperty("cinemaName").GetString()));
    }

    [Fact(DisplayName = "TC48 Ghế đã bán không giữ được nữa")]
    public async Task BookedSeatCannotBeHeld()
    {
        var (buyer, _, _, _) = await api.SignUpAsync();
        var (other, _, _, _) = await api.SignUpAsync();
        var (showtimeId, _, seats) = await FreshShowtimeAsync(buyer);
        var seat = Seat(seats, "A1");
        var holdId = await HoldOkAsync(buyer, showtimeId, seat.Id);
        var booking = await (await CreateBookingAsync(buyer, showtimeId, holdId, [seat.Id])).Content.ReadFromJsonAsync<JsonElement>();
        await buyer.PostAsJsonAsync($"/api/bookings/{booking.GetProperty("id").GetString()}/pay", new { Method = "Card" });

        Assert.Equal(HttpStatusCode.Conflict, (await HoldAsync(other, showtimeId, seat.Id)).StatusCode);
    }

    [Fact(DisplayName = "TC49 Tạo đơn với danh sách ghế khác ghế đã giữ trả 409; combo sai trả 422")]
    public async Task BookingMustMatchHold()
    {
        var (client, _, _, _) = await api.SignUpAsync();
        var (showtimeId, _, seats) = await FreshShowtimeAsync(client);
        var held = Seat(seats, "D1").Id;
        var holdId = await HoldOkAsync(client, showtimeId, held);

        Assert.Equal(HttpStatusCode.Conflict, (await CreateBookingAsync(client, showtimeId, holdId, [Seat(seats, "D2").Id])).StatusCode);
        Assert.Equal((HttpStatusCode)422,
            (await CreateBookingAsync(client, showtimeId, holdId, [held], new() { ["khong-co"] = 1 })).StatusCode);
        Assert.Equal((HttpStatusCode)422,
            (await CreateBookingAsync(client, showtimeId, holdId, [held], new() { ["cb1"] = 11 })).StatusCode);
    }

    [Fact(DisplayName = "TC50 Người khác không xem, không thanh toán được đơn của mình (404)")]
    public async Task BookingIsPrivate()
    {
        var (owner, _, _, _) = await api.SignUpAsync();
        var (other, _, _, _) = await api.SignUpAsync();
        var (showtimeId, _, seats) = await FreshShowtimeAsync(owner);
        var seat = Seat(seats, "E1").Id;
        var holdId = await HoldOkAsync(owner, showtimeId, seat);
        var id = (await (await CreateBookingAsync(owner, showtimeId, holdId, [seat])).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetString();

        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/bookings/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync($"/api/bookings/{id}/pay", new { Method = "Momo" })).StatusCode);
        // Người khác cũng không dùng được holdId của mình.
        Assert.Equal(HttpStatusCode.Conflict, (await CreateBookingAsync(other, showtimeId, holdId, [seat])).StatusCode);
    }

    [Fact(DisplayName = "TC51 Lượt giữ ghế hết hạn: đơn thành Expired và không thanh toán được")]
    public async Task ExpiredHold()
    {
        var (client, _, _, _) = await api.SignUpAsync();
        var (showtimeId, _, seats) = await FreshShowtimeAsync(client);
        var seat = Seat(seats, "F2").Id;
        var holdId = await HoldOkAsync(client, showtimeId, seat);
        var id = (await (await CreateBookingAsync(client, showtimeId, holdId, [seat])).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetString();

        await api.WithDbAsync(db => db.SeatHolds.Where(h => h.HoldId == holdId)
            .ExecuteUpdateAsync(set => set.SetProperty(h => h.ExpiresAtUtc, DateTime.UtcNow.AddSeconds(-1))));

        Assert.Equal("Expired", (await client.GetFromJsonAsync<JsonElement>($"/api/bookings/{id}")).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync($"/api/bookings/{id}/pay", new { Method = "Momo" })).StatusCode);
        Assert.Equal("Available", Seat(await SeatsAsync(client, showtimeId), "F2").Status);
    }

    [Fact(DisplayName = "TC52 Suất chiếu đã bắt đầu thì không giữ ghế được (409)")]
    public async Task StartedShowtime()
    {
        var (client, _, _, _) = await api.SignUpAsync();
        // Phòng riêng cho test, vì database chặn suất chiếu chồng giờ trong cùng phòng.
        var key = Guid.NewGuid().ToString("N")[..6];
        string cinemaId = api.NextShowtime().GetProperty("cinemaId").GetString()!;
        await api.WithDbAsync(async db =>
        {
            db.Auditoriums.Add(new Auditorium { Id = $"test-{key}", CinemaId = cinemaId, Name = "Phòng test", TotalColumns = 15 });
            db.Seats.Add(new Seat { Id = $"test-{key}-A1", AuditoriumId = $"test-{key}", Row = "A", Number = 1, Type = "Standard",
                GridColumn = 1, ColumnSpan = 1, IsAvailable = true });
            db.Showtimes.Add(new Showtime
            {
                Id = $"test-past-{key}", MovieId = "m01", AuditoriumId = $"test-{key}",
                StartTimeUtc = DateTime.UtcNow.AddMinutes(-10), EndTimeUtc = DateTime.UtcNow.AddMinutes(100),
                Format = "TwoD", Language = "Subtitled", BasePrice = 85_000
            });
            await db.SaveChangesAsync();
        });
        var response = await HoldAsync(client, $"test-past-{key}", $"test-{key}-A1");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("đã bắt đầu", await response.Content.ReadAsStringAsync());
    }

    [Fact(DisplayName = "TC53 Thanh toán mô phỏng qua trang hóa đơn")]
    public async Task DemoCheckoutPage()
    {
        var (client, _, _, _) = await api.SignUpAsync();
        var (showtimeId, _, seats) = await FreshShowtimeAsync(client);
        var seat = Seat(seats, "H4").Id;
        var holdId = await HoldOkAsync(client, showtimeId, seat);
        var id = (await (await CreateBookingAsync(client, showtimeId, holdId, [seat])).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetString();

        var link = await (await client.PostAsync($"/api/bookings/{id}/demo-checkout", null)).Content.ReadFromJsonAsync<JsonElement>();
        var path = link.GetProperty("path").GetString()!;
        using var browser = api.CreateClient();
        var page = await browser.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains(link.GetProperty("code").GetString()!, await page.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.SeeOther, (await browser.PostAsync(path, null)).StatusCode);
        Assert.Equal("Paid", (await client.GetFromJsonAsync<JsonElement>($"/api/bookings/{id}")).GetProperty("status").GetString());
        Assert.NotEqual(HttpStatusCode.OK, (await browser.GetAsync("/demo-checkout/link-gia")).StatusCode);
    }
}
