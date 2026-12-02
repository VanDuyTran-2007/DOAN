using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using CineBook.Models;
using CineBook.Services.Interfaces;

namespace CineBook.Services;

public sealed class ApiAccountService : IAuthService, IAccountService, ISocialAuthService
{
    private readonly ApiTransport api;
    private readonly HttpClient client;
    private readonly AppState state;
    private readonly ILocationService locations;

    public ApiAccountService(ApiTransport api, AppState state, ILocationService locations)
    {
        this.api = api;
        client = api.Http;
        this.state = state;
        this.locations = locations;
        api.SessionExpired += () =>
        {
            if (client is SessionHttpClient session) session.ClearCookie();
            SetCurrentUser(null);
        };
    }

    public User? CurrentUser { get; private set; }
    public event EventHandler? AuthStateChanged;
    private long _avatarRevision;

    public Task<AuthResult> SignInAsync(string identity, string password, CancellationToken ct = default) =>
        AuthenticateAsync("api/auth/sign-in", new { identity, password }, ct);

    public Task<AuthResult> SignUpAsync(SignUpRequest request, CancellationToken ct = default) =>
        AuthenticateAsync("api/auth/sign-up", request, ct);

    private async Task<AuthResult> AuthenticateAsync<T>(string path, T request, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync(path, request, ct);
        if (!response.IsSuccessStatusCode)
            return new AuthResult(false, await ApiTransport.ReadErrorAsync(response, ct), null,
                InvalidCredentials: path == "api/auth/sign-in" && response.StatusCode == HttpStatusCode.Unauthorized);

        var result = await ApiTransport.ReadAsync<AuthResult>(response, ct);
        SetCurrentUser(result.User);
        if (result.Success && result.User is { RequiresPasswordSetup: false } user)
        {
            await ExchangeDesktopSessionAsync(ct);
            if (ReferenceEquals(CurrentUser, user)) _ = LoadProfileAfterSignInAsync(user, _avatarRevision);
        }
        return result;
    }

    public async Task<AuthResult> AuthenticateAsync(string provider, bool link, CancellationToken ct)
    {
        if (provider is not ("Google" or "Facebook"))
            throw new ArgumentOutOfRangeException(nameof(provider));
        if (client.BaseAddress is not { Scheme: "https" } origin)
            return new AuthResult(false, "Đăng nhập Google/Facebook cần địa chỉ API HTTPS.", null);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        try
        {
            var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            using var start = await client.PostAsJsonAsync($"api/auth/external/{provider.ToLowerInvariant()}/start",
                new { port = 0, challenge, link }, token);
            if (!start.IsSuccessStatusCode) return new AuthResult(false, await ApiTransport.ReadErrorAsync(start, token), null);

            var launch = await ApiTransport.ReadAsync<ExternalLaunch>(start, token);
            var browser = new Uri(origin, launch.BrowserPath);
            if (browser.GetLeftPart(UriPartial.Authority) != origin.GetLeftPart(UriPartial.Authority))
                throw new HttpRequestException("Địa chỉ đăng nhập không hợp lệ.");
            using var process = Process.Start(new ProcessStartInfo(browser.AbsoluteUri) { UseShellExecute = true });
            var result = await WaitForSocialResultAsync(launch.Flow, verifier, token);
            if (result.Success && !link)
            {
                if (result.User is not { } user)
                    return new AuthResult(false, "Máy chủ chưa trả về tài khoản CineBook. Hãy thử đăng nhập lại.", null);

                SetCurrentUser(user);
                if (!user.RequiresPasswordSetup)
                {
                    await ExchangeDesktopSessionAsync(token);
                    if (ReferenceEquals(CurrentUser, user)) _ = LoadProfileAfterSignInAsync(user, _avatarRevision);
                }
            }
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            return new AuthResult(false, "Phiên đăng nhập đã hết hạn. Hãy thử lại.", null);
        }
    }

    private async Task<AuthResult> WaitForSocialResultAsync(Guid flow, string verifier, CancellationToken ct)
    {
        while (true)
        {
            using var response = await client.PostAsJsonAsync("api/auth/external/complete", new { flow, verifier }, ct);
            if (response.StatusCode != HttpStatusCode.Accepted)
                return response.IsSuccessStatusCode
                    ? await ApiTransport.ReadAsync<AuthResult>(response, ct)
                    : new AuthResult(false, await ApiTransport.ReadErrorAsync(response, ct), null);

            await Task.Delay(TimeSpan.FromSeconds(3), ct);
        }
    }

    private async Task LoadProfileAfterSignInAsync(User user, long avatarRevision)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            using var response = await client.GetAsync("api/account", timeout.Token);
            if (!response.IsSuccessStatusCode || !ReferenceEquals(CurrentUser, user)) return;

            var profile = await ApiTransport.ReadAsync<AccountProfile>(response, timeout.Token);
            if (!ReferenceEquals(CurrentUser, user) || profile.Id != user.Id) return;

            ApplyPreferredCity(profile);
            await RefreshAvatarAsync(profile, avatarRevision, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException
                                   or IOException or FormatException or NotSupportedException)
        {
            // Việc tải hồ sơ bổ sung độc lập với phiên đăng nhập đã được xác nhận.
        }
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record ExternalLaunch(Guid Flow, string BrowserPath);

    internal async Task RestoreDesktopSessionAsync(CancellationToken ct)
    {
        if (client is not SessionHttpClient { HasSavedSession: true }) return;
        try
        {
            using var response = await client.GetAsync("api/auth/desktop-session/me", ct);
            await api.CheckAsync(response, ct);
            var user = await ApiTransport.ReadAsync<User>(response, ct);
            SetCurrentUser(user);
            if (!user.RequiresPasswordSetup) _ = LoadProfileAfterSignInAsync(user, _avatarRevision);
        }
        catch (Exception ex) when (ex is HttpRequestException or CineBookApiException or JsonException or OperationCanceledException)
        {
            // A subsequent sign-in can establish a fresh desktop session.
        }
    }

    private async Task ExchangeDesktopSessionAsync(CancellationToken ct)
    {
        if (client is not SessionHttpClient session) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try { await session.ExchangeAsync(timeout.Token); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            // Older API deployments still use the session cookie.
        }
    }

    public async Task SignOutAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await client.PostAsync("api/auth/sign-out", null, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
        finally
        {
            if (client is SessionHttpClient session) session.ClearCookie();
            state.PreferredCity = null;
            SetCurrentUser(null);
        }
    }

    public async Task<AccountProfile> GetProfileAsync(CancellationToken ct)
    {
        var avatarRevision = _avatarRevision;
        using var response = await client.GetAsync("api/account", ct);
        await api.CheckAsync(response, ct);
        var profile = await ApiTransport.ReadAsync<AccountProfile>(response, ct);
        await RefreshAvatarAsync(profile, avatarRevision, ct);
        return profile;
    }

    public async Task<AccountProfile> SaveAsync(AccountChanges changes, CancellationToken ct)
    {
        using var response = await client.PutAsJsonAsync("api/account", changes, ct);
        await api.CheckAsync(response, ct);
        var profile = await ApiTransport.ReadAsync<AccountProfile>(response, ct);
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

    private async Task RefreshAvatarAsync(AccountProfile profile, long revision, CancellationToken ct)
    {
        if (!IsCurrentAvatarRequest(profile.Id, revision) || profile.RequiresPasswordSetup) return;
        if (!profile.HasAvatar)
        {
            state.AccountAvatar = null;
            return;
        }

        try
        {
            using var response = await client.GetAsync("api/account/avatar", ct);
            if (!response.IsSuccessStatusCode) return;
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (IsCurrentAvatarRequest(profile.Id, revision))
                state.AccountAvatar = DecodeAvatar(bytes);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or FormatException or NotSupportedException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            // Lỗi ảnh tạm thời vẫn cho phép hiển thị thông tin hồ sơ.
        }
    }

    public async Task<AccountProfile> UploadAvatarAsync(byte[] png, CancellationToken ct)
    {
        var avatarRevision = _avatarRevision;
        var avatar = DecodeAvatar(png);
        using var form = new MultipartFormDataContent();
        var photo = new ByteArrayContent(png) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } };
        form.Add(photo, "photo", "avatar.png");
        using var response = await client.PutAsync("api/account/avatar", form, ct);
        await api.CheckAsync(response, ct);
        var profile = await ApiTransport.ReadAsync<AccountProfile>(response, ct);
        if (IsCurrentAvatarRequest(profile.Id, avatarRevision))
        {
            _avatarRevision++;
            state.AccountAvatar = avatar;
        }
        return profile;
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

    public async Task<IReadOnlyList<AccountVoucher>> GetVouchersAsync(CancellationToken ct)
    {
        using var response = await client.GetAsync("api/account/vouchers", ct);
        await api.CheckAsync(response, ct);
        return await ApiTransport.ReadAsync<AccountVoucher[]>(response, ct);
    }

    public async Task VerifyPasswordAsync(string password, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync("api/account/password/verify", new { password }, ct);
        await api.CheckAsync(response, ct);
    }

    public async Task ChangePasswordAsync(string current, string next, string confirmation, CancellationToken ct)
    {
        using var response = await client.PutAsJsonAsync("api/account/password",
            new { currentPassword = current, newPassword = next, confirmation }, ct);
        await api.CheckAsync(response, ct);
        await ExchangeDesktopSessionAsync(ct);
    }

    public async Task SetInitialPasswordAsync(string next, string confirmation, CancellationToken ct)
    {
        using var response = await client.PutAsJsonAsync("api/account/password/setup",
            new { newPassword = next, confirmation }, ct);
        await api.CheckAsync(response, ct);
        SetCurrentUser(await ApiTransport.ReadAsync<User>(response, ct));
        await ExchangeDesktopSessionAsync(ct);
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

internal sealed class SessionHttpClient : HttpClient
{
    private readonly HttpClientHandler handler;
    private readonly DesktopSessionHandler desktop;

    internal SessionHttpClient(HttpClientHandler handler, Uri origin) : this(handler, new DesktopSessionHandler(origin, handler)) { }

    private SessionHttpClient(HttpClientHandler handler, DesktopSessionHandler desktop) : base(desktop)
    {
        this.handler = handler;
        this.desktop = desktop;
    }

    internal Task ExchangeAsync(CancellationToken ct) => desktop.ExchangeAsync(this, ct);
    internal bool HasSavedSession => desktop.HasSavedSession;

    public void ClearCookie()
    {
        desktop.Clear();
        foreach (Cookie cookie in handler.CookieContainer.GetAllCookies())
            cookie.Expired = true;
    }
}
