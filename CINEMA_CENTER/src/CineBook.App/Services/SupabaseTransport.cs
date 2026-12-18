using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CineBook.Services;

public sealed class SupabaseTransport
{
    private readonly HttpClient http;
    private readonly string sessionFile;
    private readonly object sessionLock = new();
    private string? sessionToken;
    private long sessionVersion;

    internal event Action? SessionExpired;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public SupabaseTransport(HttpClient http, Uri supabaseOrigin, string publishableKey)
    {
        this.http = http;
        this.http.BaseAddress = new Uri(supabaseOrigin, "rest/v1/");
        this.http.DefaultRequestHeaders.Remove("apikey");
        this.http.DefaultRequestHeaders.Add("apikey", publishableKey);

        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CineBook");
        Directory.CreateDirectory(dir);
        var hostHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(supabaseOrigin.Host)))[..12];
        sessionFile = Path.Combine(dir, $"supabase-session-{hostHash}.dat");
        sessionToken = LoadSavedToken();
    }

    internal string? SessionToken
    {
        get { lock (sessionLock) return sessionToken; }
    }

    internal bool HasSavedSession => !string.IsNullOrWhiteSpace(SessionToken);

    internal void SaveSession(string? token)
    {
        lock (sessionLock)
        {
            sessionVersion++;
            sessionToken = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
            try
            {
                if (sessionToken is null)
                {
                    if (File.Exists(sessionFile)) File.Delete(sessionFile);
                }
                else
                {
                    var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(sessionToken), null, DataProtectionScope.CurrentUser);
                    File.WriteAllBytes(sessionFile, encrypted);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                // Keep in-memory session even if disk persistence is blocked.
            }
        }
    }

    internal void ClearSession() => SaveSession(null);

    internal Task<T> RpcAsync<T>(string functionName, object? parameters, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        long version;
        lock (sessionLock) version = sessionVersion;
        var request = CallRpcAsync<T>(functionName, parameters, version);
        _ = request.ContinueWith(static failed => { _ = failed.Exception; },
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return request.WaitAsync(ct);
    }

    private async Task<T> CallRpcAsync<T>(string functionName, object? parameters, long requestSessionVersion)
    {
        using var response = await http.PostAsJsonAsync($"rpc/{functionName}", parameters ?? new { }, Json, CancellationToken.None);
        if (!response.IsSuccessStatusCode)
            throw await ReadRpcExceptionAsync(response, requestSessionVersion);

        var value = await response.Content.ReadFromJsonAsync<T>(Json, CancellationToken.None);
        if (value is null && default(T) is not null)
            throw new HttpRequestException("Supabase trả về dữ liệu trống.");
        return value!;
    }

    private async Task<CineBookApiException> ReadRpcExceptionAsync(HttpResponseMessage response, long requestSessionVersion)
    {
        string? code = null;
        string? message = null;
        try
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken.None);
            if (body.ValueKind == JsonValueKind.Object)
            {
                if (body.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) code = c.GetString();
                if (body.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) message = m.GetString();
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { }

        var raw = message ?? "";
        HttpStatusCode status;
        if (raw.StartsWith("FORBIDDEN:", StringComparison.Ordinal))
        {
            status = HttpStatusCode.Forbidden;
        }
        else if (code == "42501" || raw.StartsWith("UNAUTHORIZED:", StringComparison.Ordinal))
        {
            status = HttpStatusCode.Unauthorized;
            bool shouldExpire;
            lock (sessionLock) shouldExpire = sessionVersion == requestSessionVersion && sessionToken is not null;
            if (shouldExpire)
            {
                ClearSession();
                SessionExpired?.Invoke();
            }
        }
        else if (code == "P0002" || raw.StartsWith("NOT_FOUND:", StringComparison.Ordinal))
        {
            status = HttpStatusCode.NotFound;
        }
        else if (code is "23505" or "23514" || raw.StartsWith("CONFLICT:", StringComparison.Ordinal))
        {
            status = HttpStatusCode.Conflict;
        }
        else if (code == "22023" || raw.StartsWith("BAD_REQUEST:", StringComparison.Ordinal))
        {
            status = HttpStatusCode.BadRequest;
        }
        else if (code == "PGRST002")
        {
            status = HttpStatusCode.ServiceUnavailable;
            return new CineBookApiException(status,
                "Supabase Data API chưa được bật hoặc chưa mở schema public. Hãy bật Data API trong Supabase Dashboard → Integrations → Data API.");
        }
        else
        {
            status = response.StatusCode;
        }

        var clean = StripPrefix(raw);
        if (string.IsNullOrWhiteSpace(clean))
            clean = status == HttpStatusCode.Unauthorized
                ? "Bạn cần đăng nhập lại."
                : "Không thể hoàn thành yêu cầu trên Supabase. Vui lòng thử lại.";

        return new CineBookApiException(status, clean);
    }

    private static string StripPrefix(string message)
    {
        ReadOnlySpan<string> prefixes = ["UNAUTHORIZED:", "NOT_FOUND:", "CONFLICT:", "BAD_REQUEST:", "FORBIDDEN:"];
        foreach (var prefix in prefixes)
        {
            if (message.StartsWith(prefix, StringComparison.Ordinal))
                return message[prefix.Length..].Trim();
        }
        return message.Trim();
    }

    private string? LoadSavedToken()
    {
        try
        {
            if (!File.Exists(sessionFile)) return null;
            var encrypted = File.ReadAllBytes(sessionFile);
            var decrypted = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            var text = Encoding.UTF8.GetString(decrypted).Trim();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return null;
        }
    }
}
