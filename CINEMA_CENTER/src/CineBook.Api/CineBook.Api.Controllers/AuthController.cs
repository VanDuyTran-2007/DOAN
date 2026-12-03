using System.Security.Claims;
using CineBook.Api.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using CineBook.Api.Services;

namespace CineBook.Api.Controllers;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(AccountAuthenticationService accounts, DesktopTokens tokens) : ControllerBase
{
    [HttpPost("sign-in")]
    public async Task<IActionResult> SignIn(SignInDto request, CancellationToken ct) =>
        await SignInAccountAsync(await accounts.SignInAsync(request, ct));

    [HttpPost("sign-up")]
    public async Task<IActionResult> SignUp(SignUpDto request, CancellationToken ct) =>
        await SignInAccountAsync(await accounts.SignUpAsync(request, ct));

    private async Task<IActionResult> SignInAccountAsync(User user)
    {
        await StartSessionAsync(HttpContext, user);
        return Ok(new { Success = true, User = ToUser(user) });
    }

    [Authorize]
    [AllowDuringPasswordSetup]
    [HttpPost("sign-out")]
    public async Task<IActionResult> SignOutAccount(CancellationToken ct)
    {
        await tokens.RevokeAsync(User, ct);
        await HttpContext.SignOutAsync();
        return NoContent();
    }

    [Authorize(AuthenticationSchemes = CookieAuthenticationDefaults.AuthenticationScheme)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [HttpPost("desktop-session")]
    public async Task<IActionResult> IssueDesktopSession(CancellationToken ct)
    {
        if (!Request.IsHttps || User.HasClaim("password_setup", "true")) return Forbid();
        return Ok(await tokens.IssueAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct));
    }

    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [HttpPost("desktop-session/refresh")]
    public async Task<IActionResult> RefreshDesktopSession(DesktopRefreshDto request, CancellationToken ct)
    {
        if (!Request.IsHttps) return BadRequest();
        return Ok(await tokens.RefreshAsync(request.RefreshToken, ct));
    }

    [Authorize]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [HttpGet("desktop-session/me")]
    public async Task<IActionResult> GetDesktopUser(CancellationToken ct) =>
        Ok(ToUser(await tokens.GetUserAsync(User.FindFirstValue(ClaimTypes.NameIdentifier)!, ct)));

    internal static object ToUser(User user) =>
        new { user.Id, user.FullName, user.Email, user.Phone, user.AvatarUrl, user.MemberTier,
            RequiresPasswordSetup = user.PasswordHash.Length == 0 };

    internal static Task StartSessionAsync(HttpContext context, User user)
    {
        var identity = new ClaimsIdentity(CookieAuthenticationDefaults.AuthenticationScheme);
        identity.AddClaim(new(ClaimTypes.NameIdentifier, user.Id));
        identity.AddClaim(new("session_version", user.SessionVersion.ToString("N")));
        if (user.PasswordHash.Length == 0) identity.AddClaim(new("password_setup", "true"));
        return context.SignInAsync(new ClaimsPrincipal(identity));
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class AllowDuringPasswordSetupAttribute : Attribute;

public sealed record DesktopRefreshDto([System.ComponentModel.DataAnnotations.StringLength(76)] string RefreshToken);
