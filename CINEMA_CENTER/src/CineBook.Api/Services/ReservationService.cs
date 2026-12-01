using System.Data;
using CineBook.Api.Data;
using CineBook.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Seat = CineBook.Api.Data.Seat;
using Booking = CineBook.Api.Data.Booking;
using Showtime = CineBook.Api.Data.Showtime;
using Combo = CineBook.Api.Data.Combo;
using SeatHold = CineBook.Api.Data.SeatHold;

namespace CineBook.Api.Services;

public sealed class ReservationService(CineBookDbContext db)
{
    public async Task<object> GetSeatMapAsync(string id, CancellationToken ct)
    {
        // All reads see one reservation snapshot, including transitions from held to booked.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var showtime = await LockShowtimeAsync(id, ct);
        var seats = await SeatsFor(showtime).OrderBy(s => s.Row).ThenBy(s => s.Number).ToListAsync(ct);
        var booked = await ActiveBookings(id).Select(s => s.SeatId).ToHashSetAsync(ct);
        var held = await ActiveHolds(id, DateTime.UtcNow).Select(s => s.SeatId).ToHashSetAsync(ct);
        await transaction.CommitAsync(ct);

        return new
        {
            ShowtimeId = id, AuditoriumName = showtime.Auditorium?.Name ?? "Phòng 1",
            TotalColumns = showtime.Auditorium?.TotalColumns ?? 15,
            Rows = seats.GroupBy(s => s.Row).Select(row => new
            {
                Label = row.Key, Seats = row.Select(s => new
                {
                    s.Id, s.Row, s.Number, Type = SeatKind(s),
                    Status = !s.IsAvailable ? "Unavailable" : booked.Contains(s.Id) ? "Booked" : held.Contains(s.Id) ? "Holding" : "Available",
                    Price = Price(showtime, s), s.GridColumn, s.ColumnSpan
                })
            })
        };
    }

    public async Task<object> HoldAsync(string userId, string id, IReadOnlyList<string> seatIds, CancellationToken ct)
    {
        if (seatIds.Count is < 1 or > 8 || seatIds.Distinct().Count() != seatIds.Count)
            throw new ServiceException(422, "Hãy chọn từ 1 đến 8 ghế khác nhau.");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var showtime = await LockShowtimeAsync(id, ct);
        var now = DateTime.UtcNow;
        if (showtime.StartTimeUtc <= now)
            throw new ServiceException(409, "Suất chiếu đã bắt đầu.");
        if (await SeatsFor(showtime).CountAsync(s => s.IsAvailable && seatIds.Contains(s.Id), ct) != seatIds.Count)
            throw new ServiceException(422, "Có ghế không hợp lệ hoặc không thuộc phòng chiếu.");
        if (await ActiveBookings(id).AnyAsync(s => seatIds.Contains(s.SeatId), ct) ||
            await ActiveHolds(id, now).AnyAsync(s => seatIds.Contains(s.SeatId), ct))
            throw new ServiceException(409, "Một hoặc nhiều ghế đã được giữ hoặc đặt.");

        // Database cascade removes expired hold rows and their seat rows in the same transaction.
        await db.SeatHolds.Where(h => h.ShowtimeId == id && h.ExpiresAtUtc <= now).ExecuteDeleteAsync(ct);
        var expires = now.AddMinutes(10);
        if (showtime.StartTimeUtc < expires) expires = showtime.StartTimeUtc;
        var hold = new SeatHold { HoldId = Guid.NewGuid().ToString("N"), UserId = userId,
            ShowtimeId = id, CreatedAtUtc = now, ExpiresAtUtc = expires };
        db.SeatHolds.Add(hold);
        db.SeatHoldSeats.AddRange(seatIds.Select(seatId => new SeatHoldSeat
        {
            HoldId = hold.HoldId, SeatId = seatId, ShowtimeId = id
        }));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new { hold.HoldId, ExpiresAt = Utc(hold.ExpiresAtUtc) };
    }

    public async Task ReleaseAsync(string userId, string holdId, CancellationToken ct)
    {
        var showtimeId = await db.SeatHolds.Where(h => h.HoldId == holdId && h.UserId == userId)
            .Select(h => h.ShowtimeId).SingleOrDefaultAsync(ct);
        if (showtimeId is null) return;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await LockShowtimeAsync(showtimeId, ct);
        await db.SeatHolds.Where(h => h.HoldId == holdId && h.UserId == userId).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public Task<List<Combo>> GetCombosAsync(CancellationToken ct) =>
        db.Combos.AsNoTracking().OrderBy(c => c.Price).ToListAsync(ct);

    public async Task<object> CreateAsync(string userId, string showtimeId, string holdId,
        IReadOnlyList<string> seatIds, IReadOnlyDictionary<string, int> quantities, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(holdId) || seatIds.Count is < 1 or > 8 || quantities.Count > 30 ||
            quantities.Values.Any(q => q is < 1 or > 10))
            throw new ServiceException(422, "Thông tin đặt vé không hợp lệ.");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var showtime = await LockShowtimeAsync(showtimeId, ct);
        var existing = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(
            b => b.UserId == userId && b.ShowtimeId == showtimeId && b.IdempotencyKey == holdId, ct);
        if (existing is not null)
        {
            var savedSeats = await BookingSeats(existing.Id).ToListAsync(ct);
            var savedCombos = await db.BookingCombos.Where(c => c.BookingId == existing.Id)
                .ToDictionaryAsync(c => c.ComboId, c => c.Qty, ct);
            if (!seatIds.ToHashSet().SetEquals(savedSeats.Select(s => s.Id)) ||
                savedCombos.Count != quantities.Count || savedCombos.Any(c => quantities.GetValueOrDefault(c.Key) != c.Value))
                throw new ServiceException(409, "Đơn đã được tạo với lựa chọn khác. Hãy giữ ghế lại.");
            return Map(existing, showtime, savedSeats);
        }

        var now = DateTime.UtcNow;
        var hold = await FindHoldAsync(userId, showtimeId, holdId, now, ct);
        var heldSeats = await db.SeatHoldSeats.Where(s => s.HoldId == holdId).Select(s => s.SeatId).ToListAsync(ct);
        if (heldSeats.Count != seatIds.Count || !seatIds.ToHashSet().SetEquals(heldSeats))
            throw new ServiceException(409, "Danh sách ghế khác với ghế đã giữ.");
        var seats = await SeatsFor(showtime).Where(s => s.IsAvailable && seatIds.Contains(s.Id)).ToListAsync(ct);
        if (seats.Count != seatIds.Count || await ActiveBookings(showtimeId).AnyAsync(s => seatIds.Contains(s.SeatId), ct))
            throw new ServiceException(409, "Một hoặc nhiều ghế đã hết chỗ.");

        var comboIds = quantities.Keys.ToArray();
        var combos = await db.Combos.Where(c => comboIds.Contains(c.Id)).ToListAsync(ct);
        if (combos.Count != comboIds.Length)
            throw new ServiceException(422, "Có combo không hợp lệ.");

        var tier = await db.Users.Where(u => u.Id == userId).Select(u => u.MemberTier).SingleAsync(ct);
        var subtotal = seats.Sum(s => Price(showtime, s)) + combos.Sum(c => c.Price * quantities[c.Id]);
        var id = Guid.NewGuid().ToString("N");
        var booking = new Booking { Id = id, Code = "CB" + id[..12].ToUpperInvariant(), UserId = userId,
            ShowtimeId = showtimeId, IdempotencyKey = holdId, Status = "Pending",
            CreatedAtUtc = now, ExpiresAtUtc = hold.ExpiresAtUtc,
            TotalAmount = subtotal - MemberPricing.DiscountAmount(subtotal, MemberPricing.ReadTier(tier)) };
        db.Bookings.Add(booking);
        db.BookingSeats.AddRange(seats.Select(s => new BookingSeat { BookingId = id, ShowtimeId = showtimeId,
            SeatId = s.Id, Price = Price(showtime, s), IsActive = false }));
        db.BookingCombos.AddRange(combos.Select(c => new BookingCombo { BookingId = id,
            ComboId = c.Id, Qty = quantities[c.Id], UnitPrice = c.Price }));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Map(booking, showtime, seats);
    }

    public async Task<object> PayDemoAsync(string userId, string id, string method, CancellationToken ct)
    {
        if (method is not ("Momo" or "ZaloPay" or "VnPay" or "Card"))
            throw new ServiceException(422, "Phương thức thanh toán không hợp lệ.");

        var showtimeId = await db.Bookings.Where(b => b.Id == id && b.UserId == userId)
            .Select(b => b.ShowtimeId).SingleOrDefaultAsync(ct)
            ?? throw new ServiceException(404, "Không tìm thấy đơn đặt vé.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var showtime = await LockShowtimeAsync(showtimeId, ct);
        var booking = await db.Bookings.SingleAsync(b => b.Id == id && b.UserId == userId, ct);
        var seats = await BookingSeats(id).ToListAsync(ct);
        if (booking.Status == "Paid") return Map(booking, showtime, seats);

        var now = DateTime.UtcNow;
        if (booking.Status != "Pending" || booking.ExpiresAtUtc <= now || showtime.StartTimeUtc <= now)
            throw new ServiceException(409, "Đơn đặt vé đã hết hạn.");
        var hold = await FindHoldAsync(userId, showtimeId, booking.IdempotencyKey ?? "", now, ct);
        var ids = seats.Select(s => s.Id).ToArray();
        var held = await db.SeatHoldSeats.Where(s => s.HoldId == hold.HoldId).Select(s => s.SeatId).ToListAsync(ct);
        if (!ids.ToHashSet().SetEquals(held) || await ActiveBookings(showtimeId).AnyAsync(s => ids.Contains(s.SeatId), ct))
            throw new ServiceException(409, "Ghế đã hết chỗ hoặc không còn được giữ.");

        booking.Status = "Paid";
        await db.BookingSeats.Where(s => s.BookingId == id).ExecuteUpdateAsync(update => update.SetProperty(s => s.IsActive, true), ct);
        db.SeatHolds.Remove(hold);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Map(booking, showtime, seats);
    }

    public async Task<IReadOnlyList<object>> GetTicketsAsync(string userId, CancellationToken ct)
    {
        var bookings = await db.Bookings.AsNoTracking().Where(b => b.UserId == userId && b.Status == "Paid")
            .Include(b => b.Showtime).ThenInclude(s => s!.Movie)
            .Include(b => b.Showtime).ThenInclude(s => s!.Auditorium).ThenInclude(a => a!.Cinema)
            .OrderByDescending(b => b.CreatedAtUtc).ToListAsync(ct);
        var ids = bookings.Select(b => b.Id).ToArray();
        var seats = await (from bs in db.BookingSeats.AsNoTracking()
            join seat in db.Seats.AsNoTracking() on bs.SeatId equals seat.Id
            where ids.Contains(bs.BookingId)
            select new { bs.BookingId, seat }).ToListAsync(ct);
        var byBooking = seats.ToLookup(s => s.BookingId, s => s.seat);
        return bookings.Where(b => b.Showtime is not null).Select(b => Map(b, b.Showtime!, byBooking[b.Id])).ToArray();
    }

    private async Task<Showtime> LockShowtimeAsync(string id, CancellationToken ct)
    {
        // All reservation writers lock the same persisted row, including across API instances.
        FormattableString command = db.Database.IsNpgsql()
            ? (FormattableString)$"SELECT 1 AS \"Value\" FROM cinebook.\"Showtimes\" WHERE \"Id\" = {id} FOR UPDATE"
            : $"SELECT 1 AS [Value] FROM dbo.[Showtimes] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {id}";
        var locked = await db.Database.SqlQuery<int>(command).ToListAsync(ct);
        if (locked.Count == 0) throw new ServiceException(404, "Suất chiếu không tồn tại.");
        return await db.Showtimes.AsNoTracking().Include(s => s.Movie).Include(s => s.Auditorium)
            .ThenInclude(a => a!.Cinema).SingleAsync(s => s.Id == id, ct);
    }

    private async Task<SeatHold> FindHoldAsync(string userId, string showtimeId, string holdId, DateTime now, CancellationToken ct) =>
        await db.SeatHolds.SingleOrDefaultAsync(h => h.HoldId == holdId && h.ShowtimeId == showtimeId &&
            h.UserId == userId && h.ExpiresAtUtc > now, ct)
        ?? throw new ServiceException(409, "Lượt giữ ghế không hợp lệ hoặc đã hết hạn.");

    private IQueryable<Seat> SeatsFor(Showtime showtime) => db.Seats.AsNoTracking().Where(s => s.AuditoriumId == showtime.AuditoriumId);
    private IQueryable<BookingSeat> ActiveBookings(string id) =>
        db.BookingSeats.AsNoTracking().Where(s => s.ShowtimeId == id && s.IsActive);
    private IQueryable<SeatHoldSeat> ActiveHolds(string id, DateTime now) =>
        from s in db.SeatHoldSeats.AsNoTracking()
        join h in db.SeatHolds.AsNoTracking() on s.HoldId equals h.HoldId
        where s.ShowtimeId == id && h.ExpiresAtUtc > now
        select s;
    private IQueryable<Seat> BookingSeats(string id) =>
        from bs in db.BookingSeats.AsNoTracking()
        join s in db.Seats.AsNoTracking() on bs.SeatId equals s.Id
        where bs.BookingId == id
        select s;

    private static string SeatKind(Seat seat) => seat.Type.ToUpperInvariant() switch
    {
        "VIP" => "Vip", "COUPLE" or "SWEETBOX" => "Couple", _ => "Standard"
    };
    private static decimal Price(Showtime showtime, Seat seat) => SeatKind(seat) switch
    {
        "Vip" => showtime.BasePrice + 25_000, "Couple" => showtime.BasePrice * 2 + 10_000, _ => showtime.BasePrice
    };
    private static DateTimeOffset Utc(DateTime date) => new(DateTime.SpecifyKind(date, DateTimeKind.Utc));
    private static object Map(Booking booking, Showtime showtime, IEnumerable<Seat> seats) => new
    {
        booking.Id, booking.Code, MovieTitle = showtime.Movie?.Title ?? "",
        CinemaName = showtime.Auditorium?.Cinema?.Name ?? "", AuditoriumName = showtime.Auditorium?.Name ?? "",
        StartTime = Utc(showtime.StartTimeUtc).ToOffset(TimeSpan.FromHours(7)),
        SeatLabels = seats.OrderBy(s => s.Row).ThenBy(s => s.Number).Select(s => $"{s.Row}{s.Number}").ToArray(),
        booking.TotalAmount, booking.Status
    };
}
