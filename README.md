# Quản lý rạp phim

Dự án đồ án quản lý rạp phim xây dựng bằng WPF trên .NET Framework 4.7.2.

## Tình trạng hiện tại

- Có solution `cinema.slnx` và ứng dụng WPF `cinema/cinema.csproj`.
- `App.xaml` khởi chạy cửa sổ `MainWindow`.
- Cửa sổ chính hiện là giao diện khởi tạo trống.
- Chưa có chức năng nghiệp vụ hoặc cơ sở dữ liệu được triển khai.

## Mở dự án

Mở `cinema.slnx` bằng Visual Studio có hỗ trợ WPF và .NET Framework 4.7.2. Nếu máy chưa có Developer Pack tương ứng, cài đặt .NET Framework 4.7.2 Developer Pack trước khi build.

## Hướng phát triển đề xuất

1. Phân tích yêu cầu và thiết kế cơ sở dữ liệu.
2. Quản lý phim, phòng chiếu và suất chiếu.
3. Chọn ghế, đặt/bán vé và lưu giao dịch.
4. Quản lý tài khoản, khách hàng và phân quyền.
5. Thống kê doanh thu, kiểm thử và hoàn thiện báo cáo.

## Cấu trúc

```text
cinema.slnx
cinema/
  cinema.csproj
  App.xaml
  MainWindow.xaml
  Properties/
```
