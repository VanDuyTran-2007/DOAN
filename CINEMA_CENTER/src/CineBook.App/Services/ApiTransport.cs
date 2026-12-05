using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CineBook.Services;

public sealed class CineBookApiException(HttpStatusCode statusCode, string message) : Exception(message)
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}

public sealed class ApiTransport(HttpClient http)
{
    internal HttpClient Http => http;
    internal event Action? SessionExpired;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    internal Task<T> GetAsync<T>(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Rời trang hoặc đổi phim chỉ ngừng chờ, không cắt ngang yêu cầu HTTP (tránh Visual Studio dừng ở
        // TaskCanceledException). Yêu cầu bỏ dở vẫn bị giới hạn bởi HttpClient.Timeout.
        var request = FetchAsync<T>(path);
        _ = request.ContinueWith(static failed => { _ = failed.Exception; },
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return request.WaitAsync(ct);
    }

    private async Task<T> FetchAsync<T>(string path)
    {
        using var response = await http.GetAsync(path, CancellationToken.None);
        await CheckAsync(response, CancellationToken.None);
        return await ReadAsync<T>(response, CancellationToken.None);
    }

    internal async Task CheckAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        // A late response from the signed-out session must not clear the new session.
        if (response.StatusCode == HttpStatusCode.Unauthorized &&
            (http is not SessionHttpClient session || session.IsCurrentSession(response.RequestMessage)))
            SessionExpired?.Invoke();
        throw new CineBookApiException(response.StatusCode, await ReadErrorAsync(response, ct));
    }

    internal static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct) =>
        await response.Content.ReadFromJsonAsync<T>(Json, ct)
        ?? throw new HttpRequestException("API trả về dữ liệu trống.");

    internal static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            if (problem.ValueKind == JsonValueKind.Object &&
                problem.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                return detail.GetString()!;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { }

        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Bạn cần đăng nhập lại.",
            HttpStatusCode.BadRequest => "Vui lòng kiểm tra thông tin đã nhập.",
            _ => "Không thể hoàn thành yêu cầu. Vui lòng thử lại."
        };
    }
}
