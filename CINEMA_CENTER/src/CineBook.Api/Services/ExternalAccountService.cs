using System.ComponentModel.DataAnnotations;
using CineBook.Api.Controllers;
using CineBook.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace CineBook.Api.Services;

public sealed class ExternalAccountService(CineBookDbContext db)
{
    internal async Task<User> ResolveAsync(ExternalProfile profile, CancellationToken ct)
    {
        var link = await db.ExternalLogins.Include(row => row.User)
            .SingleOrDefaultAsync(row => row.Provider == profile.Provider && row.Subject == profile.Subject, ct);
        if (profile.Owner is { } linkedOwner)
            return await LinkAsync(profile, linkedOwner, link, ct);

        var user = link?.User;
        if (user is null)
        {
            var email = profile.Email?.Trim().ToLowerInvariant();
            if (email is not { Length: > 0 and <= 254 } || !new EmailAddressAttribute().IsValid(email))
                throw new ServiceException(422, "Nhà cung cấp chưa trả về email hợp lệ. Hãy kiểm tra email và quyền chia sẻ email.");
            if (await db.Users.AnyAsync(row => row.Email == email, ct)) throw new ServiceException(409, "Email đã có tài khoản CineBook. Hãy đăng nhập bằng mật khẩu và liên kết trong Chi tiết tài khoản.");

            var name = profile.FullName?.Trim();
            if (string.IsNullOrWhiteSpace(name)) name = email.Split('@', 2)[0];
            user = new User
            {
                Id = "u-" + Guid.NewGuid().ToString("N"),
                FullName = name.Length <= 100 ? name : name[..100],
                Email = email,
                CreatedAtUtc = DateTime.UtcNow,
                SessionVersion = Guid.NewGuid()
            };
            db.ExternalLogins.Add(new ExternalLogin { Provider = profile.Provider, Subject = profile.Subject, User = user });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException ex) when (AccountAuthenticationService.IsDuplicateContact(ex))
            {
                throw new ServiceException(409, "Tài khoản vừa được tạo hoặc liên kết. Hãy thử đăng nhập lại.");
            }
        }
        if (user.IsLocked) throw new ServiceException(423, "Tài khoản đã bị khóa.");

        return user;
    }

    private async Task<User> LinkAsync(ExternalProfile profile, string owner, ExternalLogin? link, CancellationToken ct)
    {
        if (link is not null && link.UserId != owner)
            throw new ServiceException(409, "Tài khoản mạng xã hội này đã liên kết với tài khoản CineBook khác.");

        var user = await db.Users.SingleOrDefaultAsync(row => row.Id == owner && !row.IsLocked, ct);
        if (user is null || user.PasswordHash.Length == 0) throw new ServiceException(401, "Bạn cần đăng nhập lại.");
        if (link is null)
        {
            db.ExternalLogins.Add(new ExternalLogin { Provider = profile.Provider, Subject = profile.Subject, UserId = owner });
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException ex) when (AccountAuthenticationService.IsDuplicateContact(ex))
            {
                throw new ServiceException(409, $"Liên kết {profile.Provider} đã tồn tại.");
            }
        }
        return user;
    }

}
