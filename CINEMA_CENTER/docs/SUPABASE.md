# Chuyển CineBookDB từ SQL Server sang Supabase

Tạo một project Supabase mới dành cho CineBook. API tiếp tục xử lý đăng nhập, tài khoản và các nghiệp vụ hiện có. Các bảng mới nằm trong schema `cinebook` dành cho backend. Giữ schema đó ngoài danh sách **Exposed schemas** của Supabase Data API.

## Kết nối từ máy đang có SQL Server nguồn

1. Trong Supabase Dashboard, mở **Connect → Session pooler**. Lấy **Host** và **User**, rồi tải chứng chỉ CA ở phần cài đặt database. Cần mật khẩu database đã đặt khi tạo project. [Hướng dẫn kết nối của Supabase](https://supabase.com/docs/guides/database/connecting-to-postgres)
2. Dừng API đang chạy rồi mở PowerShell tại thư mục chứa solution. Dùng host, username và đường dẫn chứng chỉ thực tế. Script hỏi mật khẩu bằng ô nhập ẩn và lưu vào .NET User Secrets trên máy này.

   ```powershell
   & '.\scripts\Set-SupabaseConnection.ps1' -PoolerHost 'aws-0-region.pooler.supabase.com' -PoolerUsername 'postgres.projectref' -RootCertificate 'C:\path\prod-ca.crt'
   ```

3. Chuyển dữ liệu vào database đích trống. Nguồn là `ConnectionStrings:DefaultConnection` của API. Lệnh tự áp dụng migration PostgreSQL, sao chép dữ liệu theo thứ tự quan hệ và in số dòng mỗi bảng sau khi hoàn tất. Dừng các phiên ghi vào SQL Server nguồn trong lúc chuyển.

   ```powershell
   dotnet run --project src/CineBook.Api --launch-profile https -- --import-sql-server
   ```

   Dữ liệu nghiệp vụ được sao chép theo một giao dịch PostgreSQL. Tài khoản, liên kết OAuth và ảnh đại diện được chuyển cùng các bảng khác. Mã phiên tài khoản được tạo lại, nên cần đăng nhập lại. Với mật khẩu nguồn còn dạng cũ `PLAIN:`, bản sao tại đích được băm trước khi ghi. SQL Server nguồn chỉ được đọc.

4. Chạy **CineBook - HTTPS Local**, mở `https://localhost:7085/api/movies` rồi thử đăng nhập bằng một tài khoản đã chuyển. Trên Supabase, vào **Table Editor** và chọn schema `cinebook` để kiểm tra dữ liệu. Nếu cần quay về SQL Server trên máy phát triển, dừng API và xóa khóa sau khỏi User Secrets.

   ```powershell
   dotnet user-secrets remove 'ConnectionStrings:Supabase' --project src/CineBook.Api
   ```

`--init-db` dùng để tạo database mới có dữ liệu mẫu. Khi chuyển dữ liệu hiện có, dùng `--import-sql-server` trên project đích trống trước khi chạy API.

## Cho cả nhóm dùng API

Khi triển khai `CineBook.Api` lên một dịch vụ host HTTPS, lưu chuỗi kết nối ở cấu hình bí mật `ConnectionStrings__Supabase` của host. Nếu dùng `SSL Mode=VerifyFull`, đường dẫn `Root Certificate` phải trỏ tới chứng chỉ trên host đó. Sau đó cấu hình WPF trên mỗi máy qua `CineBook__ApiBaseUrl`, trỏ vào URL HTTPS của **CineBook.Api**. [Hướng dẫn triển khai API chung](SHARED_API.md)
