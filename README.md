# CineBook – Quản lý và đặt vé rạp phim

Đồ án môn IT008 (Lập trình trực quan). CineBook là ứng dụng đặt vé xem phim cho nhiều hệ thống rạp (CGV, Lotte Cinema, BHD Star, Cinestar), gồm app Windows và API phía máy chủ. Tên phim, suất chiếu và thanh toán đều là dữ liệu mô phỏng.

## Chức năng

- Xem phim đang chiếu và sắp chiếu; lọc theo thể loại, trạng thái, định dạng.
- Tìm rạp theo hãng, thành phố, quận; xem lịch chiếu của từng rạp.
- Đăng ký, đăng nhập (email/SĐT, Google, Facebook), quản lý hồ sơ và đổi mật khẩu.
- Đặt vé: chọn suất, giữ ghế, chọn bắp nước, thanh toán mô phỏng.
- Xem lại vé đã mua kèm mã QR.

## Công nghệ

| Phần | Công nghệ |
|---|---|
| App | WPF trên .NET 10, MVVM (CommunityToolkit.Mvvm) |
| API | ASP.NET Core, Entity Framework Core, SignalR |
| Database | SQL Server hoặc Supabase PostgreSQL |
| Test | xUnit |

## Chạy dự án

**Cần có:** Windows, .NET SDK 10, SQL Server (mặc định `localhost`). Visual Studio cần bản hỗ trợ .NET 10 với workload **.NET desktop development**.

Mọi lệnh dưới đây chạy từ thư mục `CINEMA_CENTER`.

1. Khởi tạo database lần đầu (hoặc khi có migration mới):

   ```powershell
   dotnet run --project src/CineBook.Api --launch-profile https -- --init-db
   ```

2. Tin cậy chứng chỉ phát triển nếu máy chưa có:

   ```powershell
   dotnet dev-certs https --trust
   ```

3. Mở `CINEMA_CENTER.slnx` bằng Visual Studio, chọn profile **CineBook - HTTPS Local** rồi bấm Start. App và API cùng chạy, API ở `https://localhost:7085/`.

Muốn dùng dữ liệu chung của nhóm, chọn profile **CineBook - API Chung** (xem [SHARED_API.md](CINEMA_CENTER/docs/SHARED_API.md)).

## Kiểm thử

```powershell
dotnet test CINEMA_CENTER.slnx
```

Test cần SQL Server `localhost` đăng nhập bằng Windows. Test tự tạo database tạm và xóa khi xong, không đụng vào `CineBookDB`.

## Cấu trúc

```text
CINEMA_CENTER/
├─ CINEMA_CENTER.slnx
├─ src/
│  ├─ CineBook.App/        app WPF
│  └─ CineBook.Api/        API ASP.NET Core
├─ tests/
│  ├─ CineBook.Api.Tests/  test API và dữ liệu
│  └─ CineBook.App.Tests/  test logic giao diện, app gọi API
├─ database/               script database
├─ scripts/                script cấu hình
├─ docs/                   tài liệu
└─ Dockerfile              triển khai API
```

## Tài liệu

- [Hướng dẫn chi tiết, màn hình và quy ước code](CINEMA_CENTER/README.md)
- [Ghi chú backend](CINEMA_CENTER/docs/BACKEND_NOTES.md)
- [Danh sách test case](CINEMA_CENTER/docs/TEST_CASES.md)
- [Dùng API và database chung](CINEMA_CENTER/docs/SHARED_API.md)
- [Chuyển dữ liệu sang Supabase](CINEMA_CENTER/docs/SUPABASE.md)
- [Cấu hình đăng nhập Google và Facebook](CINEMA_CENTER/docs/SOCIAL_LOGIN.md)
