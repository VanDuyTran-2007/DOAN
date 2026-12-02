using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CineBook.Services;

internal sealed class DesktopSessionHandler(Uri origin, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    private const string SessionRoute = "api/auth/desktop-session";
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CineBook", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(origin.AbsoluteUri))) + ".session");
    private TokenPair? tokens;

    internal async Task ExchangeAsync(HttpClient client, CancellationToken ct)
    {
        if (origin.Scheme != "https") return;
        await gate.WaitAsync(ct);
        try
        {
            using var response = await client.PostAsync(SessionRoute, null, ct);
            if (response.IsSuccessStatusCode) Save(await ApiTransport.ReadAsync<TokenPair>(response, ct));
            else Save(null);
        }
        finally { gate.Release(); }
    }

    internal void Clear() => Save(null);
    internal bool HasSavedSession => origin.Scheme == "https" && File.Exists(path);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        if (origin.Scheme != "https" || !origin.IsBaseOf(uri) ||
            uri.AbsolutePath.StartsWith("/api/auth/", StringComparison.OrdinalIgnoreCase) &&
            !uri.AbsolutePath.EndsWith("/sign-out", StringComparison.OrdinalIgnoreCase) &&
            !uri.AbsolutePath.EndsWith("/desktop-session/me", StringComparison.OrdinalIgnoreCase) &&
            !uri.AbsolutePath.StartsWith("/api/auth/external/", StringComparison.OrdinalIgnoreCase))
            return await base.SendAsync(request, ct);

        await gate.WaitAsync(ct);
        try
        {
            var refresh = tokens?.RefreshToken;
            if (tokens is null && uri.AbsolutePath.EndsWith("/desktop-session/me", StringComparison.OrdinalIgnoreCase))
            {
                refresh ??= ReadRefreshToken();
            }
            if (refresh is not null && (tokens is null || tokens.AccessExpiresAt <= DateTimeOffset.UtcNow.AddSeconds(30)))
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, SessionRoute + "/refresh"))
                {
                    Content = JsonContent.Create(new { refreshToken = refresh })
                };
                using var response = await base.SendAsync(message, ct);
                if (response.IsSuccessStatusCode) Save(await ApiTransport.ReadAsync<TokenPair>(response, ct));
                else if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound) Save(null);
                else throw new HttpRequestException(await ApiTransport.ReadErrorAsync(response, ct), null, response.StatusCode);
            }
            if (tokens is { } current) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.AccessToken);
        }
        finally { gate.Release(); }
        return await base.SendAsync(request, ct);
    }

    private string? ReadRefreshToken()
    {
        try
        {
            return File.Exists(path)
                ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser))
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { return null; }
    }

    private void Save(TokenPair? value)
    {
        tokens = value;
        try
        {
            if (value is null) File.Delete(path);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var protectedToken = ProtectedData.Protect(Encoding.UTF8.GetBytes(value.RefreshToken), null, DataProtectionScope.CurrentUser);
                var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temporaryPath, protectedToken);
                    File.Move(temporaryPath, path, overwrite: true);
                }
                finally { File.Delete(temporaryPath); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            System.Diagnostics.Trace.TraceWarning("Could not update CineBook's protected local session.");
        }
    }

    private sealed record TokenPair(string AccessToken, string RefreshToken, DateTimeOffset AccessExpiresAt);
}
