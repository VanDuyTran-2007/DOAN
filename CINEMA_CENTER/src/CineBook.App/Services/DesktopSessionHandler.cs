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
    private static readonly HttpRequestOptionsKey<long> SessionVersionKey = new("CineBook.SessionVersion");
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object sessionSync = new();
    private readonly string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CineBook", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(origin.AbsoluteUri))) + ".session");
    private volatile TokenPair? tokens;
    private long sessionVersion;

    internal async Task ExchangeAsync(HttpClient client, CancellationToken ct)
    {
        if (origin.Scheme != "https") return;
        var version = Interlocked.Read(ref sessionVersion);
        using var response = await client.PostAsync(SessionRoute, null, ct);
        if (response.IsSuccessStatusCode)
        {
            var pair = await ApiTransport.ReadAsync<TokenPair>(response, ct);
            SaveIfCurrent(version, pair);
        }
    }

    internal void Clear()
    {
        lock (sessionSync)
        {
            Interlocked.Increment(ref sessionVersion);
            Save(null);
        }
    }

    private void SaveIfCurrent(long version, TokenPair? pair)
    {
        lock (sessionSync)
        {
            if (sessionVersion == version) Save(pair);
        }
    }
    internal bool HasSavedSession => origin.Scheme == "https" && File.Exists(path);
    internal bool IsCurrentSession(HttpRequestMessage? request) =>
        request is not null &&
        request.Options.TryGetValue(SessionVersionKey, out var version) &&
        version == Interlocked.Read(ref sessionVersion);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        request.Options.Set(SessionVersionKey, Interlocked.Read(ref sessionVersion));
        if (origin.Scheme != "https" || !origin.IsBaseOf(uri) ||
            uri.AbsolutePath.StartsWith("/api/auth/", StringComparison.OrdinalIgnoreCase) &&
            !uri.AbsolutePath.EndsWith("/sign-out", StringComparison.OrdinalIgnoreCase) &&
            !uri.AbsolutePath.EndsWith("/desktop-session/me", StringComparison.OrdinalIgnoreCase) &&
            !uri.AbsolutePath.StartsWith("/api/auth/external/", StringComparison.OrdinalIgnoreCase))
            return await SendWithDiagnosticsAsync(request, ct);

        var restoring = uri.AbsolutePath.EndsWith("/desktop-session/me", StringComparison.OrdinalIgnoreCase);
        var current = tokens;
        if (restoring && current is null || current is not null && current.AccessExpiresAt <= DateTimeOffset.UtcNow.AddSeconds(30))
        {
            await gate.WaitAsync(ct);
            try
            {
                var version = Interlocked.Read(ref sessionVersion);
                current = tokens;
                var refresh = current?.RefreshToken ?? (restoring ? ReadRefreshToken() : null);
                if (refresh is not null && (current is null || current.AccessExpiresAt <= DateTimeOffset.UtcNow.AddSeconds(30)))
                {
                    using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, SessionRoute + "/refresh"))
                    {
                        Content = JsonContent.Create(new { refreshToken = refresh })
                    };
                    using var response = await SendWithDiagnosticsAsync(message, ct);
                    if (response.IsSuccessStatusCode) SaveIfCurrent(version, await ApiTransport.ReadAsync<TokenPair>(response, ct));
                    else if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound) SaveIfCurrent(version, null);
                    else throw new HttpRequestException(await ApiTransport.ReadErrorAsync(response, ct), null, response.StatusCode);
                }
            }
            finally { gate.Release(); }
        }
        if (tokens is { } active) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", active.AccessToken);
        return await SendWithDiagnosticsAsync(request, ct);
    }

    private async Task<HttpResponseMessage> SendWithDiagnosticsAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try { return await base.SendAsync(request, ct); }
        catch (OperationCanceledException)
        {
            System.Diagnostics.Trace.TraceInformation("CineBook HTTP canceled: {0} {1}", request.Method, request.RequestUri?.AbsolutePath);
            throw;
        }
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
