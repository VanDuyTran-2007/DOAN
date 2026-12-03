using System.Data;
using System.Security.Cryptography;
using System.Text;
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

public sealed class ReservationService(CineBookDbContext db, SeatUpdates updates, TicketPricing pricing)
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
        var seats = await SeatsFor(showtime).ToListAsync(ct);
        var selected = seatIds.ToHashSet(StringComparer.Ordinal);
        if (seats.Count(s => s.IsAvailable && selected.Contains(s.Id)) != seatIds.Count)
            throw new ServiceException(422, "Có ghế không hợp lệ hoặc không thuộc phòng chiếu.");
        var occupied = await ActiveBookings(id).Select(s => s.SeatId)
            .Union(ActiveHolds(id, now).Select(s => s.SeatId)).ToHashSetAsync(ct);
        if (selected.Overlaps(occupied))
            throw new ServiceException(409, "Một hoặc nhiều ghế đã được giữ hoặc đặt.");
        EnsureNoSingleGap(seats, selected, occupied);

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
        await updates.NotifyAsync(id);
        return new { hold.HoldId, ExpiresAt = Utc(hold.ExpiresAtUtc) };
    }

    public async Task ReleaseAsync(string userId, string holdId, CancellationToken ct)
    {
        var showtimeId = await db.SeatHolds.Where(h => h.HoldId == holdId && h.UserId == userId)
            .Select(h => h.ShowtimeId).SingleOrDefaultAsync(ct);
        if (showtimeId is null) return;
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await LockShowtimeAsync(showtimeId, ct);
        var removed = await db.SeatHolds.Where(h => h.HoldId == holdId && h.UserId == userId).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        if (removed != 0) await updates.NotifyAsync(showtimeId);
    }

    public Task<List<Combo>> GetCombosAsync(CancellationToken ct) =>
        db.Combos.AsNoTracking().OrderBy(c => c.Price).ToListAsync(ct);

    public async Task<object> CreateAsync(string userId, string showtimeId, string holdId,
        IReadOnlyList<string> seatIds, IReadOnlyDictionary<string, int> quantities, string? requestKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(holdId) || seatIds.Count is < 1 or > 8 || seatIds.Distinct().Count() != seatIds.Count || quantities.Count > 30 ||
            quantities.Values.Any(q => q is < 1 or > 10))
            throw new ServiceException(422, "Thông tin đặt vé không hợp lệ.");
        if (requestKey is not null && (requestKey.Length is < 1 or > 128 ||
            requestKey.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.'))))
            throw new ServiceException(400, "Idempotency-Key không hợp lệ.");
        // A client key identifies one order per user. Keep the hold ID on the order for payment.
        var requestId = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{userId}\n{requestKey ?? holdId}")))[..32];

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var showtime = await LockShowtimeAsync(showtimeId, ct);
        var existing = await db.Bookings.AsNoTracking().SingleOrDefaultAsync(b => b.Id == requestId, ct)
            ?? await db.Bookings.AsNoTracking().FirstOrDefaultAsync(
                b => b.UserId == userId && b.ShowtimeId == showtimeId && b.IdempotencyKey == holdId, ct);
        if (existing is not null)
        {
            if (existing.UserId != userId || existing.ShowtimeId != showtimeId || existing.IdempotencyKey != holdId)
                throw new ServiceException(409, "Idempotency-Key đã được dùng cho đơn khác.");
            if (existing.Id != requestId && requestKey is not null && requestKey != holdId)
                throw new ServiceException(409, "Lượt giữ ghế đã có đơn dùng khóa khác.");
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
        var id = requestId;
        var booking = new Booking { Id = id, Code = "CB" + id[..12].ToUpperInvariant(), UserId = userId,
            ShowtimeId = showtimeId, IdempotencyKey = holdId, Status = "Pending",
            CreatedAtUtc = now, ExpiresAtUtc = hold.ExpiresAtUtc,
            TotalAmount = subtotal - MemberPricing.DiscountAmount(subtotal, MemberPricing.ReadTier(tier)) };
        db.Bookings.Add(booking);
        db.BookingSeats.AddRange(seats.Select(s => new BookingSeat { BookingId = id, ShowtimeId = showtimeId,
            SeatId = s.Id, Price = Price(showtime, s), IsActive = false }));
        db.BookingCombos.AddRange(combos.Select(c => new BookingCombo { BookingId = id,
            ComboId = c.Id, Qty = quantities[c.Id], UnitPrice = c.Price }));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (AccountAuthenticationService.IsDuplicateContact(ex))
        {
            throw new ServiceException(409, "Idempotency-Key đã được dùng cho đơn khác.");
        }
        await transaction.CommitAsync(ct);
        return Map(booking, showtime, seats);
    }

    public Task<object> PayDemoAsync(string userId, string id, string method, CancellationToken ct)
    {
        if (method is not ("Momo" or "ZaloPay" or "VnPay" or "Card"))
            throw new ServiceException(422, "Phương thức thanh toán không hợp lệ.");

        return PayDemoAsync(userId, id, ct);
    }

    internal async Task<object> PayDemoAsync(string userId, string id, CancellationToken ct)
    {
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

        if (await db.Bookings.Where(b => b.Id == id && b.Status == "Pending" && b.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(set => set.SetProperty(b => b.Status, "Paid"), ct) != 1)
            throw new ServiceException(409, "Đơn đặt vé đã hết hạn.");
        await db.BookingSeats.Where(s => s.BookingId == id).ExecuteUpdateAsync(update => update.SetProperty(s => s.IsActive, true), ct);
        db.SeatHolds.Remove(hold);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await updates.NotifyAsync(showtimeId);
        booking.Status = "Paid";
        return Map(booking, showtime, seats);
    }

    internal async Task<object> GetBookingAsync(string userId, string id, CancellationToken ct)
    {
        var booking = await ReadOwnedBookingAsync(userId, id, ct);
        return Map(booking, booking.Showtime!, await BookingSeats(id).ToListAsync(ct));
    }

    internal async Task<DemoInvoice> GetDemoInvoiceAsync(string userId, string id, CancellationToken ct)
    {
        var booking = await ReadOwnedBookingAsync(userId, id, ct);
        var showtime = booking.Showtime!;
        var seats = await (from line in db.BookingSeats.AsNoTracking()
                           join seat in db.Seats on line.SeatId equals seat.Id
                           where line.BookingId == id
                           orderby seat.Row, seat.Number
                           select new { seat.Row, seat.Number, line.Price }).ToListAsync(ct);
        var combos = await (from line in db.BookingCombos.AsNoTracking()
                            join combo in db.Combos on line.ComboId equals combo.Id
                            where line.BookingId == id
                            orderby combo.Name
                            select new InvoiceLine(combo.Name, line.Qty, line.UnitPrice)).ToListAsync(ct);
        var lines = seats.Select(s => new InvoiceLine($"Ghế {s.Row}{s.Number}", 1, s.Price)).Concat(combos).ToArray();
        return new(booking.Code, booking.Status, booking.TotalAmount, Utc(booking.ExpiresAtUtc),
            showtime.Movie?.Title ?? "", showtime.Auditorium?.Cinema?.Name ?? "", showtime.Auditorium?.Name ?? "",
            Utc(showtime.StartTimeUtc).ToOffset(TimeSpan.FromHours(7)), lines);
    }

    private async Task<Booking> ReadOwnedBookingAsync(string userId, string id, CancellationToken ct)
    {
        var booking = await db.Bookings.AsNoTracking()
            .Include(b => b.Showtime).ThenInclude(s => s!.Movie)
            .Include(b => b.Showtime).ThenInclude(s => s!.Auditorium).ThenInclude(a => a!.Cinema)
            .SingleOrDefaultAsync(b => b.Id == id && b.UserId == userId, ct)
            ?? throw new ServiceException(404, "Không tìm thấy đơn đặt vé.");
        var now = DateTime.UtcNow;
        if (booking.Status == "Pending" && (booking.ExpiresAtUtc <= now ||
            !await db.SeatHolds.AnyAsync(h => h.HoldId == booking.IdempotencyKey && h.UserId == userId &&
                h.ShowtimeId == booking.ShowtimeId && h.ExpiresAtUtc > now, ct)))
        {
            // Payment can complete between the two reads. Preserve a committed Paid result.
            var status = await db.Bookings.Where(b => b.Id == id).Select(b => b.Status).SingleAsync(ct);
            booking.Status = status == "Pending" ? "Expired" : status;
        }
        return booking;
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
    private static void EnsureNoSingleGap(IEnumerable<Seat> seats, HashSet<string> selected, HashSet<string> occupied)
    {
        bool Taken(Seat seat) => !seat.IsAvailable || occupied.Contains(seat.Id) || selected.Contains(seat.Id);
        foreach (var row in seats.GroupBy(s => s.Row))
        {
            var ordered = row.OrderBy(s => s.GridColumn).ToArray();
            for (var i = 1; i < ordered.Length - 1; i++)
            {
                var left = ordered[i - 1];
                var gap = ordered[i];
                var right = ordered[i + 1];
                if (left.GridColumn + left.ColumnSpan == gap.GridColumn && gap.GridColumn + gap.ColumnSpan == right.GridColumn &&
                    !Taken(gap) && Taken(left) && Taken(right) && (selected.Contains(left.Id) || selected.Contains(right.Id)))
                    throw new ServiceException(422, $"Không để trống một ghế lẻ ({gap.Row}{gap.Number}).");
            }
        }
    }

    private decimal Price(Showtime showtime, Seat seat)
    {
        var price = pricing.BasePrice(showtime);
        return SeatKind(seat) switch
        {
            "Vip" => price + 25_000, "Couple" => price * 2 + 10_000, _ => price
        };
    }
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
