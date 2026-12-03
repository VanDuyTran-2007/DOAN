# Đăng nhập Google và Facebook

Google và Facebook mở trong trình duyệt mặc định. CineBook xác thực nhà cung cấp trên máy chủ và trả kết quả về WPF. Khi một danh tính chưa liên kết đăng nhập lần đầu, CineBook nhận tên và email từ nhà cung cấp, sau đó mở **Chi tiết tài khoản** để đặt mật khẩu ban đầu. Ngày sinh, số điện thoại, thành phố và quận để trống. Sau khi đặt mật khẩu, có thể dùng mật khẩu CineBook hoặc nhà cung cấp đã liên kết để đăng nhập.

Nếu email đã tồn tại trong CineBook, đăng nhập bằng mật khẩu CineBook, sau đó chọn **Tài khoản → Chi tiết tài khoản → Liên kết Google/Facebook**. Danh tính đã liên kết với một tài khoản CineBook chỉ đăng nhập được vào tài khoản đó.

## Cấu hình máy chủ

1. Áp dụng migration trên database CineBook, rồi khởi động lại API.

   ```powershell
   dotnet run --project src/CineBook.Api --launch-profile https -- --init-db
   ```

2. Trong Google Cloud, tạo OAuth client dạng **Web application**. Trong Meta for Developers, tạo ứng dụng có Facebook Login và quyền đọc email. Thêm đúng địa chỉ callback của API vào danh sách redirect URI của từng nhà cung cấp.

   | Nhà cung cấp | HTTPS cục bộ | Ví dụ cho API chung |
   |---|---|---|
   | Google | `https://localhost:7085/signin-google` | `https://api-cinebook.example.com/signin-google` |
   | Facebook | `https://localhost:7085/signin-facebook` | `https://api-cinebook.example.com/signin-facebook` |

   Với API chung, thay tên miền ví dụ bằng địa chỉ triển khai thực tế.

   Nếu ứng dụng nhà cung cấp ở chế độ thử nghiệm, cấp quyền cho các tài khoản thử theo cài đặt của nhà cung cấp. Chính sách về miền có thể yêu cầu xác minh khi mở ứng dụng cho người dùng ngoài nhóm thử. [Google OAuth cho ứng dụng web](https://developers.google.com/identity/protocols/oauth2/web-server) · [Thiết lập Facebook Login](https://learn.microsoft.com/aspnet/core/security/authentication/social/facebook-logins)

3. Với profile **CineBook - HTTPS Local**, lưu thông tin vào User Secrets trên máy chạy API. Từ thư mục dự án, chạy script bên dưới rồi nhập các giá trị khi PowerShell hỏi. Nội dung nhập được ẩn. Dùng `-Provider Google` hoặc `-Provider Facebook` nếu chỉ cấu hình một nhà cung cấp.

   ```powershell
   .\scripts\Set-OAuthSecrets.ps1
   ```

   Sau khi lưu, khởi động lại API và thử hai nút trong WPF. User Secrets lưu cấu hình ngoài repo cho mục đích phát triển.

   Khi triển khai ngoài môi trường Development, cấu hình tương ứng bằng biến môi trường máy chủ, ví dụ `Authentication__Google__ClientId`. Máy thành viên chỉ cần truy cập được URL HTTPS của API. Các khóa của Google và Meta chỉ đặt trên máy chủ.
