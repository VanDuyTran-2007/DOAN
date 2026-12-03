using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using CineBook.Api.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace CineBook.Api.Services;

public sealed class DesktopTokens(CineBookDbContext db, IConfiguration configuration)
{
    private const string Issuer = "CineBook.Api";
    private const string Audience = "CineBook.Desktop";
    internal const string Selector = "CineBook.SessionAuthentication";
    private const string SessionClaim = "sid";

    private static SymmetricSecurityKey? GetSigningKey(IConfiguration configuration)
    {
        if (configuration["CineBook:JwtSigningKey"] is not { Length: > 0 } encoded) return null;
        var key = Convert.FromBase64String(encoded);
        if (key.Length < 32) throw new InvalidOperationException("JWT signing key must contain at least 32 random bytes.");
        return new SymmetricSecurityKey(key);
    }

    internal static void Configure(AuthenticationBuilder authentication, IConfiguration configuration)
    {
        var key = GetSigningKey(configuration);
        if (key is null) return;
        authentication.AddPolicyScheme(Selector, null, options =>
        {
            options.ForwardDefaultSelector = ctx =>
                ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    ? JwtBearerDefaults.AuthenticationScheme : CookieAuthenticationDefaults.AuthenticationScheme;
        });
        authentication.Services.PostConfigure<AuthenticationOptions>(options =>
        {
            options.DefaultAuthenticateScheme = Selector;
            options.DefaultChallengeScheme = Selector;
        });
        authentication.AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = Issuer, ValidAudience = Audience, IssuerSigningKey = key,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                ValidateIssuerSigningKey = true, ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(15)
            };
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = async context =>
                {
                    var manager = context.HttpContext.RequestServices.GetRequiredService<DesktopTokens>();
                    if (!Guid.TryParseExact(context.Principal?.FindFirstValue(SessionClaim), "N", out var id) ||
                        !await manager.ActiveSessions().AnyAsync(s => s.Id == id &&
                            s.UserId == context.Principal!.FindFirstValue(ClaimTypes.NameIdentifier), context.HttpContext.RequestAborted))
                        context.Fail("Phiên đã hết hạn.");
                }
            };
        });
    }

    public async Task<DesktopTokenPair> IssueAsync(string userId, CancellationToken ct)
    {
        var key = GetSigningKey(configuration) ?? throw new ServiceException(404, "Máy chủ đang dùng cookie phiên.");
        var user = await GetUserAsync(userId, ct);
        if (user.PasswordHash.Length == 0) throw new ServiceException(403, "Hãy đặt mật khẩu trước khi tiếp tục.");
        var session = new DesktopSession { Id = Guid.NewGuid(), UserId = userId, UserVersion = user.SessionVersion,
            ExpiresAtUtc = DateTime.UtcNow.AddDays(7) };
        var secret = NewSecret();
        session.RefreshHash = Hash(secret);
        db.DesktopSessions.Add(session);
        await db.SaveChangesAsync(ct);
        return CreatePair(key, session, secret);
    }

    internal async Task<User> GetUserAsync(string id, CancellationToken ct) =>
        await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id && !u.IsLocked, ct)
        ?? throw new ServiceException(401, "Bạn cần đăng nhập lại.");

    public async Task<DesktopTokenPair> RefreshAsync(string token, CancellationToken ct)
    {
        var key = GetSigningKey(configuration) ?? throw new ServiceException(404, "Máy chủ đang dùng cookie phiên.");
        var split = token.Split('.', 2);
        if (split.Length != 2 || !Guid.TryParseExact(split[0], "N", out var id) || split[1].Length != 43)
            throw new ServiceException(401, "Phiên đã hết hạn.");
        var hash = Hash(split[1]);
        var matching = ActiveSessions().Where(s => s.Id == id && s.RefreshHash == hash);
        var session = await matching.AsNoTracking().SingleOrDefaultAsync(ct)
            ?? throw new ServiceException(401, "Phiên đã hết hạn hoặc mã làm mới đã được dùng.");
        var next = NewSecret();
        var nextHash = Hash(next);
        if (await matching.ExecuteUpdateAsync(set => set.SetProperty(s => s.RefreshHash, nextHash), ct) != 1)
            throw new ServiceException(401, "Phiên đã hết hạn hoặc mã làm mới đã được dùng.");
        return CreatePair(key, session, next);
    }

    internal async Task RevokeAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        if (Guid.TryParseExact(user.FindFirstValue(SessionClaim), "N", out var id))
            await db.DesktopSessions.Where(s => s.Id == id && s.UserId == user.FindFirstValue(ClaimTypes.NameIdentifier))
                .ExecuteDeleteAsync(ct);
    }

    private IQueryable<DesktopSession> ActiveSessions()
    {
        var now = DateTime.UtcNow;
        return db.DesktopSessions.Where(s => s.ExpiresAtUtc > now && db.Users.Any(u =>
            u.Id == s.UserId && !u.IsLocked && u.SessionVersion == s.UserVersion));
    }

    private static string NewSecret() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(value)));

    private static DesktopTokenPair CreatePair(SymmetricSecurityKey key, DesktopSession session, string secret)
    {
        var now = DateTime.UtcNow;
        var expires = now.AddMinutes(10);
        var token = new JwtSecurityToken(Issuer, Audience,
            [new Claim(ClaimTypes.NameIdentifier, session.UserId), new Claim(SessionClaim, session.Id.ToString("N")),
             new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))],
            now, expires, new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new(new JwtSecurityTokenHandler().WriteToken(token), $"{session.Id:N}.{secret}", new DateTimeOffset(expires));
    }
}

public sealed record DesktopTokenPair(string AccessToken, string RefreshToken, DateTimeOffset AccessExpiresAt);
