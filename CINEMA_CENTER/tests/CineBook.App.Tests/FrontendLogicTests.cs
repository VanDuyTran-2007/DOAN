using CineBook.Helpers;
using CineBook.Models;
using CineBook.Services.Mock;
using CineBook.ViewModels;

namespace CineBook.App.Tests;

/// <summary>Logic phía giao diện không cần máy chủ: kiểm tra dữ liệu nhập, giá, tìm kiếm.</summary>
public sealed class FrontendLogicTests
{
    [Theory(DisplayName = "TC80 Kiểm tra email")]
    [InlineData("a@b.vn", true)]
    [InlineData("ten.ho+test@gmail.com", true)]
    [InlineData("khong-co-a-cong.com", false)]
    [InlineData("a@b", false)]
    [InlineData("a b@c.vn", false)]
    [InlineData("", false)]
    public void Email(string value, bool ok) => Assert.Equal(ok, ValidationRules.IsEmail(value));

    [Theory(DisplayName = "TC81 Kiểm tra SĐT Việt Nam 10 số bắt đầu bằng 0")]
    [InlineData("0912345678", true)]
    [InlineData("091234567", false)]
    [InlineData("09123456789", false)]
    [InlineData("1912345678", false)]
    [InlineData("09123a5678", false)]
    public void Phone(string value, bool ok) => Assert.Equal(ok, ValidationRules.IsPhone(value));

    [Fact(DisplayName = "TC82 Ngày sinh: đúng dạng dd/MM/yyyy, không ở tương lai, không quá 120 tuổi")]
    public void BirthDate()
    {
        bool Ok(string v) => ValidationRules.BirthDate(v, null!) is null;
        Assert.True(Ok("01/01/2000"));
        Assert.True(Ok(DateTime.Today.ToString("dd/MM/yyyy")));
        Assert.False(Ok("1/1/2000"));
        Assert.False(Ok("31/02/2000"));
        Assert.False(Ok("2000-01-01"));
        Assert.False(Ok(DateTime.Today.AddDays(1).ToString("dd/MM/yyyy")));
        Assert.False(Ok(DateTime.Today.AddYears(-121).ToString("dd/MM/yyyy")));
    }

    [Fact(DisplayName = "TC83 Form đăng ký chỉ cho gửi khi đủ và đúng mọi ô, mật khẩu nhập lại khớp, đồng ý điều khoản")]
    public void SignUpForm()
    {
        var form = new SignUpFormViewModel
        {
            FullName = "Nguyễn Văn A", Email = "a@cinebook.vn", Phone = "0912345678", BirthDate = "01/01/2000",
            Password = "MatKhau123", ConfirmPassword = "MatKhau123"
        };
        Assert.False(form.CanSubmit); // chưa đồng ý điều khoản
        form.AcceptTerms = true;
        Assert.True(form.CanSubmit);

        form.ConfirmPassword = "KhacNhau123";
        Assert.False(form.CanSubmit);
        form.ConfirmPassword = "MatKhau123";
        form.Password = "MatKhau999"; // đổi mật khẩu thì ô nhập lại phải báo lỗi
        Assert.False(form.CanSubmit);
        Assert.NotEmpty(form.GetErrors(nameof(form.ConfirmPassword)).Cast<object>());

        form.Password = "MatKhau123";
        form.Phone = "12345";
        Assert.False(form.CanSubmit);
    }

    [Fact(DisplayName = "TC84 Form đăng ký trống: Validate báo lỗi đủ các ô bắt buộc")]
    public void EmptySignUpForm()
    {
        var form = new SignUpFormViewModel();
        Assert.False(form.Validate());
        foreach (var field in new[] { "FullName", "Email", "Phone", "BirthDate", "Password", "ConfirmPassword", "AcceptTerms" })
            Assert.NotEmpty(form.GetErrors(field).Cast<object>());
    }

    [Fact(DisplayName = "TC85 Form đăng nhập: nhận email hoặc SĐT; sai mật khẩu thì xóa ô mật khẩu")]
    public void SignInForm()
    {
        var form = new SignInFormViewModel { Identity = "0912345678", Password = "x" };
        Assert.True(form.CanSubmit);
        form.Identity = "a@cinebook.vn";
        Assert.True(form.CanSubmit);
        form.Identity = "abc";
        Assert.False(form.CanSubmit);

        form.Identity = "a@cinebook.vn";
        form.RejectCredentials();
        Assert.Equal("", form.Password);
        Assert.True(form.CredentialsRejected);
        form.Password = "moi";
        Assert.False(form.CredentialsRejected);
    }

    [Theory(DisplayName = "TC86 Giảm giá theo hạng thành viên, làm tròn đến đồng")]
    [InlineData(MemberTier.Standard, 200_000, 0)]
    [InlineData(MemberTier.Silver, 200_000, 10_000)]
    [InlineData(MemberTier.Gold, 199_995, 20_000)]
    [InlineData(MemberTier.Platinum, 100_000, 20_000)]
    [InlineData(MemberTier.Vip, 100_001, 35_000)]
    [InlineData(MemberTier.Admin, 100_000, 0)]
    public void MemberDiscount(MemberTier tier, decimal subtotal, decimal discount) =>
        Assert.Equal(discount, MemberPricing.DiscountAmount(subtotal, tier));

    [Theory(DisplayName = "TC87 Đọc hạng thành viên từ chuỗi, chuỗi lạ thì là Standard")]
    [InlineData("gold", MemberTier.Gold)]
    [InlineData("VIP", MemberTier.Vip)]
    [InlineData("khong-co", MemberTier.Standard)]
    [InlineData(null, MemberTier.Standard)]
    public void ReadTier(string? text, MemberTier tier) => Assert.Equal(tier, MemberPricing.ReadTier(text));

    [Fact(DisplayName = "TC88 Định dạng tiền Việt Nam")]
    public void Money() => Assert.Equal("85.000 ₫", Labels.Money(85_000));

    [Fact(DisplayName = "TC90 Tìm phim theo tên tiếng Việt hoặc tên gốc, không phân biệt hoa thường")]
    public async Task MockSearch()
    {
        var movies = new MockMovieService();
        var any = MockData.Movies[0];
        Assert.Contains(await movies.SearchAsync(any.Title.ToUpperInvariant()), m => m.Id == any.Id);
        Assert.Contains(await movies.SearchAsync(any.OriginalTitle.ToLowerInvariant()), m => m.Id == any.Id);
        Assert.Empty(await movies.SearchAsync("khong-co-phim-nay"));
    }

    [Fact(DisplayName = "TC91 Mã suất chiếu dựng lại đúng suất chiếu")]
    public void ShowtimeIdRoundTrip()
    {
        var original = MockData.BuildShowtime("m01", MockData.Cinemas[0].Id, new DateTime(2026, 12, 12), 4);
        var parsed = MockData.ParseShowtime(original.Id);
        Assert.NotNull(parsed);
        Assert.Equal(original.StartTime, parsed.StartTime);
        Assert.Equal(original.Format, parsed.Format);
        Assert.Null(MockData.ParseShowtime("sai-dinh-dang"));
    }
}
