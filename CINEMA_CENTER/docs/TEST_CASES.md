# Danh sách test case CineBook

Chạy toàn bộ: `dotnet test CINEMA_CENTER.slnx` (cần SQL Server `localhost` đăng nhập Windows).
Mỗi lần chạy, test tạo một database tạm `CineBookTest_*` / `CineBookAppTest_*`, seed dữ liệu demo và xóa khi xong; không đụng vào `CineBookDB`.

## Backend – Danh mục phim, rạp, suất chiếu

File: [`tests/CineBook.Api.Tests/CatalogTests.cs`](../tests/CineBook.Api.Tests/CatalogTests.cs)

- **TC01** /health trả 200 khi kết nối được database
- **TC02** Danh sách phim đủ, không trùng Id, đủ thông tin cơ bản
- **TC03** Thể loại phim trả về khớp dữ liệu gốc của phim
- **TC04** Mọi rạp thuộc một hãng có thật
- **TC05** Lọc suất chiếu theo ngày chỉ trả suất của ngày đó (giờ Việt Nam)
- **TC06** Lọc suất chiếu theo phim và rạp
- **TC07** Giá vé cơ bản theo định dạng, cuối tuần và ngày lễ
- **TC08** Suất chiếu không tồn tại trả 404
- **TC09** Tìm rạp gần với tọa độ sai trả 400
- **TC10** Tìm rạp gần TP.HCM sắp xếp theo khoảng cách và trong bán kính
- **TC11** Phim theo rạp chỉ gồm phim đang chiếu; rạp sai trả 404
- **TC12** Combo đủ 5 loại, sắp xếp theo giá tăng dần
- **TC13** Không còn endpoint mẫu WeatherForecast

## Backend – Tài khoản

File: [`tests/CineBook.Api.Tests/AuthTests.cs`](../tests/CineBook.Api.Tests/AuthTests.cs)

- **TC20** Đăng ký thành công thì đăng nhập luôn và đọc được tài khoản
- **TC21** Email hoặc SĐT đã đăng ký trả 409
- **TC22** Đăng ký sai dữ liệu trả 400
- **TC23** Đăng ký thiếu ngày sinh trả 400
- **TC24** Đăng nhập bằng email (không phân biệt hoa thường) hoặc SĐT
- **TC25** Sai mật khẩu hoặc tài khoản không tồn tại trả 401
- **TC26** Chưa đăng nhập không đọc được tài khoản, vé, không giữ ghế được
- **TC27** Đăng xuất thì phiên cũ hết hiệu lực
- **TC28** Phiên desktop: cấp token, gọi API bằng Bearer, làm mới token
- **TC29** Đổi mật khẩu: sai mật khẩu hiện tại bị từ chối, đúng thì đăng nhập bằng mật khẩu mới
- **TC30** Cập nhật hồ sơ: đổi tên được, email phụ trùng email chính bị từ chối

## Backend – Giữ ghế, đặt vé, thanh toán

File: [`tests/CineBook.Api.Tests/BookingTests.cs`](../tests/CineBook.Api.Tests/BookingTests.cs)

- **TC40** Sơ đồ ghế: 10 hàng A–J, VIP F–H, ghế đôi hàng J, giá đúng theo loại ghế
- **TC41** Giữ 0 ghế, quá 8 ghế hoặc ghế trùng trả 422
- **TC42** Giữ ghế của phòng chiếu khác trả 422
- **TC43** Chọn ghế để trống một ghế lẻ ở giữa trả 422
- **TC44** Ghế đang được người khác giữ: hiện Holding và không giữ được nữa (409)
- **TC45** Hai người giữ cùng ghế cùng lúc: chỉ một người thành công
- **TC46** Hủy giữ ghế: người khác hủy không có tác dụng, chủ hủy thì ghế trống lại
- **TC47** Luồng đặt vé đầy đủ: giữ ghế → tạo đơn → thanh toán → vé của tôi
- **TC48** Ghế đã bán không giữ được nữa
- **TC49** Tạo đơn với danh sách ghế khác ghế đã giữ trả 409; combo sai trả 422
- **TC50** Người khác không xem, không thanh toán được đơn của mình (404)
- **TC51** Lượt giữ ghế hết hạn: đơn thành Expired và không thanh toán được
- **TC52** Suất chiếu đã bắt đầu thì không giữ ghế được (409)
- **TC53** Thanh toán mô phỏng qua trang hóa đơn

## Dữ liệu

File: [`tests/CineBook.Api.Tests/DataIntegrityTests.cs`](../tests/CineBook.Api.Tests/DataIntegrityTests.cs)

- **TC60** Mọi poster/backdrop của phim có file ảnh và được khai báo Resource trong App
- **TC61** Id phim, rạp, hãng, combo không trùng
- **TC62** Danh sách thể loại không có khoảng trắng thừa và chứa mọi thể loại của phim
- **TC63** Phim có tiêu đề, đạo diễn, mô tả, thời lượng hợp lệ; phim sắp chiếu có ngày khởi chiếu sau phim đang chiếu
- **TC64** Rạp có tọa độ hợp lệ ở Việt Nam và thuộc hãng có thật
- **TC65** Suất chiếu đã seed: không chồng giờ trong cùng phòng, đúng thời lượng phim, chỉ phim đang chiếu
- **TC66** Mỗi phim đang chiếu có suất chiếu trong 7 ngày tới
- **TC67** Thể loại và diễn viên đã seed vào bảng MovieGenres/MovieCast

## Frontend – Logic giao diện

File: [`tests/CineBook.App.Tests/FrontendLogicTests.cs`](../tests/CineBook.App.Tests/FrontendLogicTests.cs)

- **TC80** Kiểm tra email
- **TC81** Kiểm tra SĐT Việt Nam 10 số bắt đầu bằng 0
- **TC82** Ngày sinh: đúng dạng dd/MM/yyyy, không ở tương lai, không quá 120 tuổi
- **TC83** Form đăng ký chỉ cho gửi khi đủ và đúng mọi ô, mật khẩu nhập lại khớp, đồng ý điều khoản
- **TC84** Form đăng ký trống: Validate báo lỗi đủ các ô bắt buộc
- **TC85** Form đăng nhập: nhận email hoặc SĐT; sai mật khẩu thì xóa ô mật khẩu
- **TC86** Giảm giá theo hạng thành viên, làm tròn đến đồng
- **TC87** Đọc hạng thành viên từ chuỗi, chuỗi lạ thì là Standard
- **TC88** Định dạng tiền Việt Nam
- **TC90** Tìm phim theo tên tiếng Việt hoặc tên gốc, không phân biệt hoa thường
- **TC91** Mã suất chiếu dựng lại đúng suất chiếu

## Frontend ↔ Backend – App gọi API thật

File: [`tests/CineBook.App.Tests/AppApiContractTests.cs`](../tests/CineBook.App.Tests/AppApiContractTests.cs)

- **TC100** App đọc được phim đang chiếu/sắp chiếu từ API, khớp dữ liệu gốc
- **TC101** App lọc phim theo thể loại và tìm kiếm qua API
- **TC102** App đọc rạp, suất chiếu, sơ đồ ghế qua API
- **TC103** Luồng app: đăng ký → giữ ghế → tạo đơn → thanh toán → Vé của tôi
- **TC104** App báo lỗi rõ ràng khi sai mật khẩu hoặc trùng email

