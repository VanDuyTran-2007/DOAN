using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace CineBook.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class AuthTests(ApiFixture api)
{
    private static object NewAccount(string? email = null, string? phone = null, string password = "MatKhau123!",
        string fullName = "Người Kiểm Thử", DateTime? birthDate = null) => new
    {
        FullName = fullName,
        Email = email ?? $"test{Guid.NewGuid():N}@cinebook.test",
        Phone = phone ?? "09" + Random.Shared.Next(0, 100_000_000).ToString("D8"),
        Password = password,
        BirthDate = birthDate ?? new DateTime(2000, 1, 1)
    };

    [Fact(DisplayName = "TC20 Đăng ký thành công thì đăng nhập luôn và đọc được tài khoản")]
    public async Task SignUpThenAccount()
    {
        var (client, email, phone, _) = await api.SignUpAsync();
        var account = await client.GetFromJsonAsync<JsonElement>("/api/account");
        Assert.Equal(email, account.GetProperty("email").GetString());
        Assert.Equal(phone, account.GetProperty("phone").GetString());
    }

    [Fact(DisplayName = "TC21 Email hoặc SĐT đã đăng ký trả 409")]
    public async Task DuplicateContact()
    {
        var (_, email, phone, _) = await api.SignUpAsync();
        using var client = api.CreateClient();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/auth/sign-up", NewAccount(email: email.ToUpperInvariant()))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/auth/sign-up", NewAccount(phone: phone))).StatusCode);
    }

    public static TheoryData<string, object> InvalidSignUps => new()
    {
        { "email sai", NewAccount(email: "khong-phai-email") },
        { "SĐT 9 số", NewAccount(phone: "091234567") },
        { "SĐT không bắt đầu bằng 0", NewAccount(phone: "1912345678") },
        { "mật khẩu < 8 ký tự", NewAccount(password: "1234567") },
        { "họ tên 1 ký tự", NewAccount(fullName: "A") },
        { "họ tên toàn khoảng trắng", NewAccount(fullName: "     ") },
        { "ngày sinh tương lai", NewAccount(birthDate: DateTime.Today.AddDays(2)) },
        { "ngày sinh quá 120 năm", NewAccount(birthDate: new DateTime(1890, 1, 1)) },
    };

    [Theory(DisplayName = "TC22 Đăng ký sai dữ liệu trả 400")]
    [MemberData(nameof(InvalidSignUps))]
    public async Task InvalidSignUp(string reason, object body)
    {
        using var client = api.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/sign-up", body);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{reason}: {response.StatusCode}");
    }

    [Fact(DisplayName = "TC23 Đăng ký thiếu ngày sinh trả 400")]
    public async Task MissingBirthDate()
    {
        using var client = api.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/sign-up", new
        {
            FullName = "Người Kiểm Thử", Email = $"test{Guid.NewGuid():N}@cinebook.test", Phone = "0912345678", Password = "MatKhau123!"
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact(DisplayName = "TC24 Đăng nhập bằng email (không phân biệt hoa thường) hoặc SĐT")]
    public async Task SignInByEmailOrPhone()
    {
        var (_, email, phone, password) = await api.SignUpAsync();
        foreach (var identity in new[] { email.ToUpperInvariant(), "  " + email + "  ", phone })
        {
            using var client = api.CreateClient();
            var response = await client.PostAsJsonAsync("/api/auth/sign-in", new { Identity = identity, Password = password });
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{identity}: {response.StatusCode}");
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/account")).StatusCode);
        }
    }

    [Fact(DisplayName = "TC25 Sai mật khẩu hoặc tài khoản không tồn tại trả 401")]
    public async Task WrongPassword()
    {
        var (_, email, _, _) = await api.SignUpAsync();
        using var client = api.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/sign-in", new { Identity = email, Password = "SaiMatKhau1" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync("/api/auth/sign-in", new { Identity = "khongco@cinebook.test", Password = "SaiMatKhau1" })).StatusCode);
    }

    [Fact(DisplayName = "TC26 Chưa đăng nhập không đọc được tài khoản, vé, không giữ ghế được")]
    public async Task AnonymousIsRejected()
    {
        using var client = api.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/account")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me/bookings")).StatusCode);
        var showtime = api.NextShowtime().GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PostAsJsonAsync($"/api/showtimes/{Uri.EscapeDataString(showtime!)}/holds", new { SeatIds = new[] { "x" } })).StatusCode);
    }

    [Fact(DisplayName = "TC27 Đăng xuất thì phiên cũ hết hiệu lực")]
    public async Task SignOut()
    {
        var (client, _, _, _) = await api.SignUpAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/sign-out", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/account")).StatusCode);
    }

    [Fact(DisplayName = "TC28 Phiên desktop: cấp token, gọi API bằng Bearer, làm mới token")]
    public async Task DesktopSession()
    {
        var (client, email, _, _) = await api.SignUpAsync();
        var response = await client.PostAsync("/api/auth/desktop-session", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tokens = await response.Content.ReadFromJsonAsync<JsonElement>();

        using var desktop = api.CreateClient();
        desktop.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("accessToken").GetString());
        var me = await desktop.GetFromJsonAsync<JsonElement>("/api/auth/desktop-session/me");
        Assert.Equal(email, me.GetProperty("email").GetString());

        using var refresher = api.CreateClient();
        var refreshed = await refresher.PostAsJsonAsync("/api/auth/desktop-session/refresh",
            new { RefreshToken = tokens.GetProperty("refreshToken").GetString() });
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        // Refresh token chỉ dùng được một lần.
        var reused = await refresher.PostAsJsonAsync("/api/auth/desktop-session/refresh",
            new { RefreshToken = tokens.GetProperty("refreshToken").GetString() });
        Assert.NotEqual(HttpStatusCode.OK, reused.StatusCode);
    }

    [Fact(DisplayName = "TC29 Đổi mật khẩu: sai mật khẩu hiện tại bị từ chối, đúng thì đăng nhập bằng mật khẩu mới")]
    public async Task ChangePassword()
    {
        var (client, email, _, password) = await api.SignUpAsync();
        var wrong = await client.PutAsJsonAsync("/api/account/password",
            new { CurrentPassword = "SaiMatKhau1", NewPassword = "MatKhauMoi456!", Confirmation = "MatKhauMoi456!" });
        Assert.False(wrong.IsSuccessStatusCode);
        var mismatch = await client.PutAsJsonAsync("/api/account/password",
            new { CurrentPassword = password, NewPassword = "MatKhauMoi456!", Confirmation = "KhacNhau456!" });
        Assert.False(mismatch.IsSuccessStatusCode);
        var ok = await client.PutAsJsonAsync("/api/account/password",
            new { CurrentPassword = password, NewPassword = "MatKhauMoi456!", Confirmation = "MatKhauMoi456!" });
        Assert.True(ok.IsSuccessStatusCode, ok.StatusCode.ToString());

        using var other = api.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await other.PostAsJsonAsync("/api/auth/sign-in", new { Identity = email, Password = password })).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await other.PostAsJsonAsync("/api/auth/sign-in", new { Identity = email, Password = "MatKhauMoi456!" })).StatusCode);
    }

    [Fact(DisplayName = "TC30 Cập nhật hồ sơ: đổi tên được, email phụ trùng email chính bị từ chối")]
    public async Task UpdateProfile()
    {
        var (client, email, phone, _) = await api.SignUpAsync();
        var bad = await client.PutAsJsonAsync("/api/account", new { FullName = "Tên Mới", Email = email, Phone = phone, SecondaryEmail1 = email });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var ok = await client.PutAsJsonAsync("/api/account", new { FullName = "Tên Mới", Email = email, Phone = phone, City = "TP.HCM" });
        Assert.True(ok.IsSuccessStatusCode, ok.StatusCode.ToString());
        var account = await client.GetFromJsonAsync<JsonElement>("/api/account");
        Assert.Equal("Tên Mới", account.GetProperty("fullName").GetString());
    }
}
