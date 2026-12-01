# Dùng CineBook với database chung

`CineBook.Api` là API có sẵn của dự án. Khi cả nhóm dùng cùng một địa chỉ API, mọi thao tác đăng ký, đăng nhập và cập nhật hồ sơ trên WPF dùng chung SQL Server mà máy chủ API kết nối tới. Các máy chạy WPF chỉ cần địa chỉ HTTPS của API. Quản trị viên dùng SSMS kết nối trực tiếp tới SQL Server qua mạng riêng hoặc VPN.

## Thử HTTPS trên một máy

Mở `CINEMA_CENTER.slnx`, chọn **CineBook - HTTPS Local** và bấm Start để mở cả WPF lẫn API tại `https://localhost:7085/`. Nếu cần chuẩn bị database hoặc chứng chỉ phát triển, xem [README](../README.md). Kiểm tra API bằng cách mở `https://localhost:7085/api/movies`.

`localhost` luôn chỉ máy đang chạy WPF. Để dùng chung dữ liệu, các máy thành viên cần một URL HTTPS chung mà tất cả đều truy cập được.

## Triển khai cho nhóm

### Render và Supabase

Sau khi commit cấu hình triển khai đã có trên GitHub, tạo **New → Web Service** trong Render và chọn repo DOAN cùng nhánh chứa thay đổi. Chọn **Docker**, instance **Free**, **Root Directory** là `CINEMA_CENTER`, **Dockerfile Path** là `./Dockerfile`, **Docker Build Context Directory** là `.` và **Health Check Path** là `/health`. [Cấu hình Docker trên Render](https://render.com/docs/docker)

Trong **Environment**, thêm file CA tải từ Supabase vào **Secret Files** với tên `supabase-ca.crt`. Thêm ba biến từ thông tin **Session pooler**:

| Key | Value |
|---|---|
| `Supabase__Host` | Host của Session pooler |
| `Supabase__Username` | User của Session pooler |
| `Supabase__Password` | Mật khẩu database, nhập nguyên văn |

Khi dùng ba biến trên, có thể xóa biến cũ `ConnectionStrings__Supabase`. CineBook tự tạo chuỗi kết nối đến cổng 5432 với `SSL Mode=VerifyFull` và file CA trong `/etc/secrets`.

Mở [danh sách phim từ API chung](https://doan-ifri.onrender.com/api/movies) để kiểm tra kết nối. Trong Visual Studio, chọn **CineBook - API Chung** để chỉ khởi chạy WPF. Profile dùng `https://doan-ifri.onrender.com/` mặc định. Có thể đặt biến môi trường `CineBook__ApiBaseUrl` khi cần trỏ tới một API khác.

Render Free có thể mất khoảng một phút để phản hồi lần đầu sau khi ngủ. Để bật Google/Facebook trên dịch vụ chung, cấu hình các biến OAuth trên Render và khai báo callback theo hostname mới. [Cấu hình OAuth](SOCIAL_LOGIN.md) · [Biến môi trường và file bí mật trên Render](https://render.com/docs/configure-environment-variables)

### Triển khai trên máy chủ Windows

1. Chọn một máy chủ mà nhóm có quyền sử dụng, ví dụ máy chủ Windows chạy IIS. Chuẩn bị tên máy chủ và chứng chỉ HTTPS mà các máy WPF tin cậy. SQL Server có thể nằm cùng máy hoặc trong cùng mạng riêng. Xem [hướng dẫn triển khai ASP.NET Core với IIS](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/iis/?view=aspnetcore-10.0).
2. Từ thư mục dự án, build bản triển khai bằng PowerShell.

   ```powershell
   dotnet publish src/CineBook.Api -c Release
   ```

   Thư mục mặc định là `src/CineBook.Api/bin/Release/net10.0/publish`. Đưa thư mục này lên máy chủ API.
3. Trên máy chủ, đặt biến `ConnectionStrings__DefaultConnection` cho cả tiến trình khởi tạo và tiến trình chạy API. Dùng tên SQL Server và database chung đã chọn. Lưu thông tin đăng nhập SQL trong cấu hình hoặc kho bí mật trên máy chủ.

   Từ thư mục đã publish, chạy một lần bằng tài khoản có quyền áp dụng migration.

   ```powershell
   dotnet .\CineBook.Api.dll --init-db
   ```

   Sau đó chạy API dưới IIS hoặc dịch vụ có địa chỉ HTTPS cố định. Tài khoản dịch vụ API cần quyền dữ liệu mà ứng dụng sử dụng. Khi nâng cấp schema, thực hiện lại lệnh khởi tạo bằng tài khoản có quyền migration. Nếu muốn tiếp tục dùng dữ liệu đã có, trỏ API tới đúng database đó hoặc phục hồi bản sao database vào máy chủ đã chọn trước khi chạy migration.
4. Từ máy đồng nghiệp, kiểm tra `https://<địa-chỉ-api>/api/movies` trả về danh sách phim. Sau đó cấu hình WPF bằng PowerShell trong thư mục dự án.

   ```powershell
   $env:CineBook__ApiBaseUrl = 'https://api-cinebook.example.com/'
   dotnet run --project src/CineBook.App --launch-profile Local
   ```

   Thay URL ví dụ bằng URL thật. Đồng nghiệp có thể đăng ký tài khoản qua WPF khi đã được cấp quyền truy cập mạng tới API. Biến môi trường ở ví dụ áp dụng cho phiên PowerShell hiện tại và các chương trình được khởi chạy từ đó.

## Xem dữ liệu trong SSMS

1. Kết nối SSMS tới **SQL Server mà API đang dùng** và chọn đúng database. Nếu API chạy trên máy của bạn và chuỗi kết nối vẫn dùng `Server=localhost;Database=CineBookDB`, bạn có thể mở `localhost → CineBookDB` trong SSMS trên máy đó.
2. Mở [CINEBOOK_MONITOR.sql](CINEBOOK_MONITOR.sql) trong một cửa sổ query. Kết quả đầu tiên hiển thị tên SQL Server, tên database và thời điểm đọc. Các kết quả tiếp theo hiển thị số tài khoản, vé đã thanh toán, voucher đang hiệu lực và những hồ sơ gần nhất theo phiên bản dòng.
3. Khi người khác đăng ký hoặc lưu hồ sơ, bấm **F5** để chạy lại truy vấn. SQL Server đọc trạng thái đã commit tại thời điểm truy vấn. Lưới kết quả SSMS giữ nguyên ảnh chụp của lần chạy trước cho đến khi truy vấn lại.

Nếu muốn theo dõi tự động trong lúc demo, chạy [CINEBOOK_WATCH.sql](CINEBOOK_WATCH.sql) và xem tab **Messages**. Truy vấn đọc lại mỗi 5 giây trong khoảng 1 phút. Phiên bản hồ sơ tăng khi dòng tài khoản được ghi mới hoặc cập nhật. Để xem chi tiết, chạy lại truy vấn ở bước 2.

URL API dành cho WPF. Với đồng nghiệp cần xem trực tiếp trong SSMS, quản trị viên SQL cấp một danh tính riêng và quyền đọc trên các bảng hoặc view họ cần, sau đó cung cấp tên SQL Server qua mạng riêng hoặc VPN.

## Phép thử đồng bộ

- Trên máy A, dùng WPF đăng ký một tài khoản thử và chọn thành phố trong **Chi tiết tài khoản**.
- Trên máy B, mở WPF với cùng URL API và đăng nhập bằng tài khoản thử. Tải lại hồ sơ để thấy thành phố đã lưu.
- Trong SSMS, chạy lại truy vấn theo dõi để thấy tài khoản thử và phiên bản hồ sơ mới. Nếu máy B đổi thành phố rồi lưu, lần đọc tiếp theo trên máy A và trong SSMS sẽ thấy giá trị mới.

Danh mục, tài khoản, giữ ghế, tạo đơn và **Vé của tôi** dùng cùng API. Đăng nhập trước khi thử giữ ghế. Mỗi lượt giữ kéo dài tối đa 10 phút. Khi chạy demo trên Render, đặt biến môi trường `CineBook__EnableDemoPayments=true` nếu muốn thử bước xác nhận đơn. Đơn thử nghiệm được lưu trong database và không phát sinh giao dịch tiền. Sơ đồ ghế lấy trạng thái hiện tại khi mở hoặc tải lại.
