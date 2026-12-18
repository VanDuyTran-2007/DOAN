using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using CineBook.Models;
using CineBook.Services.Interfaces;

namespace CineBook.Services;

public sealed class SupabaseAccountService : IAuthService, IAccountService, ISocialAuthService
{
    private readonly SupabaseTransport supabase;
    private readonly AppState state;
    private readonly ILocationService locations;
    private long _avatarRevision;

    public SupabaseAccountService(SupabaseTransport supabase, AppState state, ILocationService locations)
    {
        this.supabase = supabase;
        this.state = state;
        this.locations = locations;
        supabase.SessionExpired += () =>
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not null && !dispatcher.CheckAccess())
                dispatcher.BeginInvoke(() => SetCurrentUser(null));
            else
                SetCurrentUser(null);
        };
    }

    public User? CurrentUser { get; private set; }
    public event EventHandler? AuthStateChanged;

    private sealed record RpcAuthResponse(bool Success, string? Error, User? User, string? SessionToken, bool InvalidCredentials = false);
    private sealed record RpcChangePasswordResponse(bool Ok, string? SessionToken);

    public async Task<AuthResult> SignInAsync(string identity, string password, CancellationToken ct = default)
    {
        var response = await supabase.RpcAsync<RpcAuthResponse>("cinebook_sign_in",
            new { p_identity = identity, p_password = password }, ct);
        if (response.Success && response.User is { } user && !string.IsNullOrWhiteSpace(response.SessionToken))
        {
            supabase.SaveSession(response.SessionToken);
            CompleteSignIn(user);
        }
        return new AuthResult(response.Success, response.Error, response.User, response.InvalidCredentials);
    }

    public async Task<AuthResult> SignUpAsync(SignUpRequest request, CancellationToken ct = default)
    {
        var response = await supabase.RpcAsync<RpcAuthResponse>("cinebook_sign_up", new
        {
            p_full_name = request.FullName,
            p_email = request.Email,
            p_phone = request.Phone,
            p_birth_date = request.BirthDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            p_password = request.Password
        }, ct);
        if (response.Success && response.User is { } user && !string.IsNullOrWhiteSpace(response.SessionToken))
        {
            supabase.SaveSession(response.SessionToken);
            CompleteSignIn(user);
        }
        return new AuthResult(response.Success, response.Error, response.User);
    }

    public Task<AuthResult> AuthenticateAsync(string provider, bool link, CancellationToken ct) =>
        Task.FromResult(new AuthResult(false,
            "Đăng nhập Google/Facebook chỉ khả dụng khi chạy kèm máy chủ API riêng. Vui lòng đăng ký hoặc đăng nhập bằng email/số điện thoại.",
            null));

    internal async Task RestoreSessionAsync(CancellationToken ct)
    {
        if (!supabase.HasSavedSession) return;
        try
        {
            var user = await supabase.RpcAsync<User>("cinebook_me", new { p_session_token = supabase.SessionToken }, ct);
            SetCurrentUser(user);
            _ = LoadProfileAfterSignInAsync(user, _avatarRevision);
        }
        catch (Exception ex) when (ex is HttpRequestException or CineBookApiException or JsonException or OperationCanceledException)
        {
            // Keep app responsive even if saved session expired or network is slow.
        }
    }

    public async Task SignOutAsync(CancellationToken ct = default)
    {
        var token = supabase.SessionToken;
        try
        {
            if (!string.IsNullOrWhiteSpace(token))
                await supabase.RpcAsync<JsonElement>("cinebook_sign_out", new { p_session_token = token }, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or CineBookApiException or OperationCanceledException) { }
        finally
        {
            supabase.ClearSession();
            state.PreferredCity = null;
            SetCurrentUser(null);
        }
    }

    public async Task<AccountProfile> GetProfileAsync(CancellationToken ct)
    {
        var revision = _avatarRevision;
        var profile = await supabase.RpcAsync<AccountProfile>("cinebook_get_profile",
            new { p_session_token = RequireToken() }, ct);
        await RefreshAvatarAsync(profile, revision, ct);
        return profile;
    }

    public async Task<AccountProfile> SaveAsync(AccountChanges changes, CancellationToken ct)
    {
        var profile = await supabase.RpcAsync<AccountProfile>("cinebook_save_profile", new
        {
            p_session_token = RequireToken(),
            p_full_name = changes.FullName,
            p_email = changes.Email,
            p_phone = changes.Phone,
            p_secondary_email1 = changes.SecondaryEmail1,
            p_secondary_email2 = changes.SecondaryEmail2,
            p_city = changes.City,
            p_district = changes.District,
            p_birth_date = changes.BirthDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        }, ct);
        if (CurrentUser is { } user)
        {
            SetCurrentUser(new User
            {
                Id = user.Id, FullName = profile.FullName, Email = profile.Email,
                Phone = profile.Phone, AvatarUrl = user.AvatarUrl, MemberTier = user.MemberTier
            });
        }
        ApplyPreferredCity(profile);
        return profile;
    }

    public async Task<AccountProfile> UploadAvatarAsync(byte[] png, CancellationToken ct)
    {
        var revision = _avatarRevision;
        var avatar = DecodeAvatar(png);
        var profile = await supabase.RpcAsync<AccountProfile>("cinebook_upload_avatar", new
        {
            p_session_token = RequireToken(),
            p_avatar_base64 = Convert.ToBase64String(png)
        }, ct);
        if (IsCurrentAvatarRequest(profile.Id, revision))
        {
            _avatarRevision++;
            state.AccountAvatar = avatar;
        }
        return profile;
    }

    public async Task<IReadOnlyList<AccountVoucher>> GetVouchersAsync(CancellationToken ct) =>
        await supabase.RpcAsync<AccountVoucher[]>("cinebook_get_vouchers",
            new { p_session_token = RequireToken() }, ct);

    public async Task VerifyPasswordAsync(string password, CancellationToken ct) =>
        await supabase.RpcAsync<JsonElement>("cinebook_verify_password",
            new { p_session_token = RequireToken(), p_password = password }, ct);

    public async Task ChangePasswordAsync(string current, string next, string confirmation, CancellationToken ct)
    {
        if (next != confirmation)
            throw new CineBookApiException(HttpStatusCode.BadRequest, "Mật khẩu xác nhận không khớp.");
        var result = await supabase.RpcAsync<RpcChangePasswordResponse>("cinebook_change_password", new
        {
            p_session_token = RequireToken(),
            p_current_password = current,
            p_new_password = next
        }, ct);
        if (!string.IsNullOrWhiteSpace(result.SessionToken))
            supabase.SaveSession(result.SessionToken);
    }

    public Task SetInitialPasswordAsync(string next, string confirmation, CancellationToken ct) =>
        throw new CineBookApiException(HttpStatusCode.BadRequest, "Tài khoản của bạn đã có mật khẩu.");

    private string RequireToken() =>
        supabase.SessionToken ?? throw new CineBookApiException(HttpStatusCode.Unauthorized, "Bạn cần đăng nhập để tiếp tục.");

    private void CompleteSignIn(User user)
    {
        SetCurrentUser(user);
        if (!ReferenceEquals(CurrentUser, user)) return;
        _ = LoadProfileAfterSignInAsync(user, _avatarRevision);
    }

    private async Task LoadProfileAfterSignInAsync(User user, long revision)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var token = supabase.SessionToken;
            if (string.IsNullOrWhiteSpace(token)) return;
            var profile = await supabase.RpcAsync<AccountProfile>("cinebook_get_profile",
                new { p_session_token = token }, timeout.Token);
            if (!ReferenceEquals(CurrentUser, user) || profile.Id != user.Id) return;
            ApplyPreferredCity(profile);
            await RefreshAvatarAsync(profile, revision, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or CineBookApiException or OperationCanceledException
                                   or JsonException or IOException or FormatException or NotSupportedException)
        {
            // Profile refresh is best-effort after sign-in.
        }
    }

    private async Task RefreshAvatarAsync(AccountProfile profile, long revision, CancellationToken ct)
    {
        if (!IsCurrentAvatarRequest(profile.Id, revision)) return;
        if (!profile.HasAvatar)
        {
            state.AccountAvatar = null;
            return;
        }
        try
        {
            var b64 = await supabase.RpcAsync<string?>("cinebook_get_avatar",
                new { p_session_token = RequireToken() }, ct);
            if (string.IsNullOrWhiteSpace(b64)) return;
            if (IsCurrentAvatarRequest(profile.Id, revision))
                state.AccountAvatar = DecodeAvatar(Convert.FromBase64String(b64));
        }
        catch (Exception ex) when (ex is HttpRequestException or CineBookApiException or IOException
                                   or FormatException or NotSupportedException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            // Temporary avatar fetch failure does not block profile view.
        }
    }

    private bool IsCurrentAvatarRequest(string userId, long revision) =>
        _avatarRevision == revision && CurrentUser?.Id == userId;

    private static BitmapImage DecodeAvatar(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 300;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void ApplyPreferredCity(AccountProfile profile)
    {
        state.PreferredCity = locations.Cities.FirstOrDefault(city =>
            string.Equals(city.City, profile.City, StringComparison.OrdinalIgnoreCase));
        if (state.PreferredCity is { } preferred) state.SelectedCity = preferred;
    }

    private void SetCurrentUser(User? user)
    {
        if (CurrentUser?.Id != user?.Id)
        {
            _avatarRevision++;
            state.AccountAvatar = null;
        }
        CurrentUser = user;
        AuthStateChanged?.Invoke(this, EventArgs.Empty);
    }
}
