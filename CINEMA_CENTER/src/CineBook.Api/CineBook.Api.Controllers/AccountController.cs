using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using CineBook.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CineBook.Api.Controllers;

[Authorize]
[ApiController]
[Route("api/account")]
public sealed class AccountController(AccountService accounts) : ControllerBase
{
    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    [HttpGet]
    [AllowDuringPasswordSetup]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await accounts.GetAsync(UserId, ct));

    [HttpPut]
    public async Task<IActionResult> Update(UpdateAccountDto request, CancellationToken ct) =>
        Ok(await accounts.UpdateAsync(UserId, request, ct));

    [HttpGet("avatar")]
    public async Task<IActionResult> GetAvatar(CancellationToken ct)
    {
        var avatar = await accounts.GetAvatarAsync(UserId, ct);
        Response.Headers.CacheControl = "no-store";
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(avatar.Bytes, avatar.ContentType);
    }

    [HttpPut("avatar")]
    [RequestSizeLimit(AccountService.MaxAvatarBytes + 8192)]
    [RequestFormLimits(MultipartBodyLengthLimit = AccountService.MaxAvatarBytes)]
    public async Task<IActionResult> UploadAvatar([FromForm] IFormFile photo, CancellationToken ct) =>
        Ok(await accounts.UploadAvatarAsync(UserId, photo, ct));

    [HttpPost("password/verify")]
    public async Task<IActionResult> VerifyPassword(VerifyAccountPasswordDto request, CancellationToken ct)
    {
        await accounts.VerifyPasswordAsync(UserId, request, ct);
        return NoContent();
    }

    [HttpPut("password")]
    public async Task<IActionResult> ChangePassword(ChangeAccountPasswordDto request, CancellationToken ct)
    {
        var user = await accounts.ChangePasswordAsync(UserId, request, ct);
        await AuthController.StartSessionAsync(HttpContext, user);
        return NoContent();
    }

    [HttpPut("password/setup")]
    [AllowDuringPasswordSetup]
    public async Task<IActionResult> SetInitialPassword(SetAccountPasswordDto request, CancellationToken ct)
    {
        var user = await accounts.SetInitialPasswordAsync(UserId, request, ct, User.HasClaim("password_setup", "true"));
        await AuthController.StartSessionAsync(HttpContext, user);
        return Ok(AuthController.ToUser(user));
    }

    [HttpGet("vouchers")]
    public async Task<IActionResult> GetVouchers(CancellationToken ct) => Ok(await accounts.GetVouchersAsync(ct));
}

public record UpdateAccountDto(
    [Required, StringLength(100, MinimumLength = 2)] string FullName,
    [Required, StringLength(254), EmailAddress] string Email,
    [RegularExpression("^0[0-9]{9}$")] string? Phone,
    [StringLength(254), EmailAddress] string? SecondaryEmail1,
    [StringLength(254), EmailAddress] string? SecondaryEmail2,
    [StringLength(100)] string? City,
    [StringLength(100)] string? District,
    DateOnly? BirthDate = null);

public record VerifyAccountPasswordDto([Required, StringLength(256)] string Password);

public record SetAccountPasswordDto(
    [Required, StringLength(256, MinimumLength = 8)] string NewPassword,
    [Required, StringLength(256)] string Confirmation);

public record ChangeAccountPasswordDto(
    [Required, StringLength(256)] string CurrentPassword,
    [Required, StringLength(256, MinimumLength = 8)] string NewPassword,
    [Required, StringLength(256)] string Confirmation);
