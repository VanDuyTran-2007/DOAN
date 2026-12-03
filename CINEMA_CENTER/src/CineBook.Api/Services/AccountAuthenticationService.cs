using CineBook.Api.Controllers;
using CineBook.Api.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CineBook.Api.Services;

public sealed class AccountAuthenticationService(CineBookDbContext db, AccountPasswords passwords)
{
    public async Task<User> SignInAsync(SignInDto request, CancellationToken ct)
    {
        var identity = request.Identity.Trim().ToLowerInvariant();
        var user = await db.Users.SingleOrDefaultAsync(row => row.Email == identity || row.Phone == identity, ct);
        if (user is null || !passwords.Verify(user, request.Password, out var upgrade))
            throw new ServiceException(401, "Email/SĐT hoặc mật khẩu không đúng.");
        if (user.IsLocked)
            throw new ServiceException(423, "Tài khoản đã bị khóa.");

        if (upgrade)
        {
            user.PasswordHash = passwords.Hash(user, request.Password);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { throw new ServiceException(409, "Vui lòng đăng nhập lại."); }
        }

        return user;
    }

    public async Task<User> SignUpAsync(SignUpDto request, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
        var birthDate = request.BirthDate is { } value ? DateOnly.FromDateTime(value) : (DateOnly?)null;
        if (request.FullName.Trim().Length < 2 || birthDate is null || birthDate > today || birthDate < today.AddYears(-120))
            throw new ServiceException(400, "Họ tên hoặc ngày sinh không hợp lệ.");

        var user = new User
        {
            Id = "u-" + Guid.NewGuid().ToString("N"),
            FullName = request.FullName.Trim(),
            Email = request.Email.Trim().ToLowerInvariant(),
            Phone = request.Phone.Trim(),
            BirthDate = birthDate,
            CreatedAtUtc = DateTime.UtcNow,
            SessionVersion = Guid.NewGuid()
        };
        user.PasswordHash = passwords.Hash(user, request.Password);
        db.Users.Add(user);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (IsDuplicateContact(ex))
        {
            throw new ServiceException(409, "Email hoặc số điện thoại đã được đăng ký.");
        }

        return user;
    }

    internal static bool IsDuplicateContact(DbUpdateException error) =>
        error.InnerException is SqlException { Number: 2601 or 2627 }
            or PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
