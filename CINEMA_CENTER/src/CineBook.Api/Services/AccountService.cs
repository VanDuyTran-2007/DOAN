using System.Buffers.Binary;
using CineBook.Api.Controllers;
using CineBook.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace CineBook.Api.Services;

public sealed class AccountService(CineBookDbContext db, AccountPasswords passwords)
{
        private const int AvatarLimit = 3;
    internal const int MaxAvatarBytes = 512 * 1024;
    private const int PasswordCheckLimit = 3;
    public async Task<object> GetAsync(string userId, CancellationToken ct)
    {
        var user = await FindAccountAsync(userId, ct);
        return await ReadProfileAsync(user, ct);
    }
    public async Task<object> UpdateAsync(string userId, UpdateAccountDto request, CancellationToken ct)
    {
        var user = await FindAccountAsync(userId, ct);

        var name = request.FullName.Trim();
        var primary = NormalizeEmail(request.Email)!;
        var secondary1 = NormalizeEmail(request.SecondaryEmail1);
        var secondary2 = NormalizeEmail(request.SecondaryEmail2);
        if (name.Length < 2 || primary == secondary1 || primary == secondary2 ||
            secondary1 is not null && secondary1 == secondary2)
            throw new ServiceException(400, "Họ tên phải có ít nhất 2 ký tự và các email phải khác nhau.");

        if (request.BirthDate is { } birthDate)
        {
            if (user.BirthDate is { } savedDate && savedDate != birthDate)
                throw new ServiceException(409, "Ngày sinh đã lưu và không thể thay đổi.");

            var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
            if (user.BirthDate is null && (birthDate > today || birthDate < today.AddYears(-120)))
                throw new ServiceException(400, "Ngày sinh không hợp lệ.");

            user.BirthDate = birthDate;
        }

        user.FullName = name;
        user.Email = primary;
        user.SecondaryEmail1 = secondary1;
        user.SecondaryEmail2 = secondary2;
        user.Phone = request.Phone?.Trim() ?? "";
        user.City = request.City?.Trim() ?? "";
        user.District = request.District?.Trim() ?? "";
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw RetryConflict(); }
        catch (DbUpdateException ex) when (AccountAuthenticationService.IsDuplicateContact(ex))
        {
            throw new ServiceException(409, "Email hoặc số điện thoại đang được tài khoản khác sử dụng.");
        }

        return await ReadProfileAsync(user, ct);
    }
    public async Task<(byte[] Bytes, string ContentType)> GetAvatarAsync(string userId, CancellationToken ct)
    {
        var user = await FindAccountAsync(userId, ct);
        if (user.AvatarBytes is null || user.AvatarContentType is null)
            throw new ServiceException(404, "Chưa có ảnh đại diện.");
        return (user.AvatarBytes, user.AvatarContentType);
    }
    public async Task<object> UploadAvatarAsync(string userId, IFormFile photo, CancellationToken ct)
    {
        var user = await FindAccountAsync(userId, ct);

        var now = DateTime.UtcNow;
        if (user.AvatarCooldownUntilUtc > now)
            throw new ServiceException(429, "Đã đổi ảnh 3 lần. Vui lòng chờ hết thời gian chờ.");
        if (photo.Length is <= 0 or > MaxAvatarBytes)
            throw new ServiceException(400, "Ảnh phải nhỏ hơn 512 KB.");

        using var data = new MemoryStream();
        await photo.CopyToAsync(data, ct);
        var bytes = data.ToArray();
        if (!IsAvatarPng(bytes))
            throw new ServiceException(400, "Ảnh đại diện gửi lên phải là PNG hợp lệ, tối đa 512 × 512 pixel.");

        if (user.AvatarCooldownUntilUtc is not null)
        {
            user.AvatarChanges = 0;
            user.AvatarCooldownUntilUtc = null;
        }
        user.AvatarBytes = bytes;
        user.AvatarContentType = "image/png";
        if (++user.AvatarChanges == AvatarLimit)
            user.AvatarCooldownUntilUtc = now.AddDays(1);

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw RetryConflict(); }
        return await ReadProfileAsync(user, ct);
    }
    public async Task VerifyPasswordAsync(string userId, VerifyAccountPasswordDto request, CancellationToken ct)
    {
        var user = await FindAccountAsync(userId, ct);
        if (user.PasswordCheckFailures >= PasswordCheckLimit) throw PasswordCheckLocked();

        var valid = passwords.Verify(user, request.Password, out var upgrade);
        user.PasswordCheckFailures = valid ? 0 : user.PasswordCheckFailures + 1;
        if (valid && upgrade)
            user.PasswordHash = passwords.Hash(user, request.Password);

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw RetryConflict(); }

        if (valid) return;
        throw user.PasswordCheckFailures >= PasswordCheckLimit
            ? PasswordCheckLocked()
            : new ServiceException(400, $"Mật khẩu chưa đúng. Còn {PasswordCheckLimit - user.PasswordCheckFailures} lần thử.");
    }
    public async Task<User> ChangePasswordAsync(string userId, ChangeAccountPasswordDto request, CancellationToken ct)
    {
        var user = await FindAccountAsync(userId, ct);
        if (request.NewPassword != request.Confirmation || request.NewPassword == request.CurrentPassword)
            throw new ServiceException(400, "Mật khẩu mới phải khác mật khẩu cũ và khớp ô xác nhận.");
        if (!passwords.Verify(user, request.CurrentPassword, out _))
            throw new ServiceException(400, "Mật khẩu cũ chưa đúng.");

        user.PasswordHash = passwords.Hash(user, request.NewPassword);
        user.PasswordCheckFailures = 0;
        user.SessionVersion = Guid.NewGuid();
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw RetryConflict(); }

        return user;
    }
    public async Task<User> SetInitialPasswordAsync(string userId, SetAccountPasswordDto request, CancellationToken ct, bool passwordSetup)
    {
        var user = await FindAccountAsync(userId, ct);
        if (!passwordSetup || user.PasswordHash.Length != 0)
            throw new ServiceException(409, "Tài khoản đã có mật khẩu. Hãy dùng chức năng đổi mật khẩu.");
        if (request.NewPassword != request.Confirmation)
            throw new ServiceException(400, "Mật khẩu mới và xác nhận chưa khớp.");

        user.PasswordHash = passwords.Hash(user, request.NewPassword);
        user.SessionVersion = Guid.NewGuid();
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw RetryConflict(); }

        return user;
    }
    public async Task<object> GetVouchersAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return await db.Vouchers.AsNoTracking().Where(voucher => voucher.StartsAtUtc <= now && voucher.EndsAtUtc > now)
            .OrderBy(voucher => voucher.EndsAtUtc)
            .Select(voucher => new { voucher.Code, voucher.Title, voucher.Description, voucher.EndsAtUtc })
            .ToListAsync(ct);
    }

    private async Task<User> FindAccountAsync(string userId, CancellationToken ct) =>
        await db.Users.SingleOrDefaultAsync(user => user.Id == userId && !user.IsLocked, ct)
        ?? throw new ServiceException(401, "Bạn cần đăng nhập lại.");

    private async Task<object> ReadProfileAsync(User user, CancellationToken ct)
    {
        var totalSpent = await db.Bookings.Where(booking => booking.UserId == user.Id && booking.Status == "Paid")
            .SumAsync(booking => booking.TotalAmount, ct);
        var linkedProviders = await db.ExternalLogins.Where(link => link.UserId == user.Id)
            .Select(link => link.Provider).ToListAsync(ct);
        var cooldown = user.AvatarCooldownUntilUtc > DateTime.UtcNow
            ? new DateTimeOffset(DateTime.SpecifyKind(user.AvatarCooldownUntilUtc.Value, DateTimeKind.Utc))
            : (DateTimeOffset?)null;
        return new
        {
            user.Id, user.FullName, user.Email, user.Phone, user.SecondaryEmail1, user.SecondaryEmail2,
            user.City, user.District, user.BirthDate, user.MemberTier, TotalSpent = totalSpent,
            HasAvatar = user.AvatarBytes is not null, AvatarCooldownUntil = cooldown,
            AvatarChangesRemaining = cooldown is not null ? 0 : user.AvatarCooldownUntilUtc is null ? AvatarLimit - user.AvatarChanges : AvatarLimit,
            PasswordCheckLocked = user.PasswordCheckFailures >= PasswordCheckLimit,
            RequiresPasswordSetup = user.PasswordHash.Length == 0, LinkedProviders = linkedProviders
        };
    }

    private static ServiceException RetryConflict() => new(409, "Tài khoản vừa thay đổi. Vui lòng thử lại.");
    private static ServiceException PasswordCheckLocked() => new(423, "Đã nhập sai 3 lần. Hãy đổi mật khẩu để mở lại tính năng xác thực.");
    private static string? NormalizeEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();

    private static bool IsAvatarPng(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 45 || !bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]) != 13 || !bytes[12..16].SequenceEqual("IHDR"u8))
            return false;

        return BinaryPrimitives.ReadUInt32BigEndian(bytes[16..]) is > 0 and <= 512 &&
            BinaryPrimitives.ReadUInt32BigEndian(bytes[20..]) is > 0 and <= 512 &&
            bytes[^12..^4].SequenceEqual(new byte[] { 0, 0, 0, 0, 73, 69, 78, 68 });
    }
}
