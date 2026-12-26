# Bên xử lý dữ liệu thứ cấp - Evidgate

**Văn bản này là bản nháp và chưa có hiệu lực.** Phải được luật sư Việt Nam phê duyệt trước khi sử dụng.

- Phiên bản: 0.1.0
- Trạng thái (status): bản nháp
- Ngày: 2026-12-26
- Danh sách này không phải là tư vấn pháp lý và chưa được luật sư rà soát.
- Không được chấp nhận hoặc ký hợp đồng dựa trên danh sách này trước khi [[COMPANY_NAME]] được đăng ký thành lập.
- Ngày áp dụng của phiên bản này: [[EFFECTIVE_DATE]]

## Nhật ký thay đổi

| Phiên bản | Ngày áp dụng | Thay đổi | Luật sư |
|---|---|---|---|
| 0.1.0 | [[EFFECTIVE_DATE]] | Danh sách nháp đầu tiên | chưa rà soát |

Danh sách này nêu các công ty sẽ xử lý dữ liệu cá nhân cho [[COMPANY_NAME]], theo những gì mã nguồn gọi tới và những gì chủ sở hữu đã chọn. Chưa có hệ thống thật, nên hiện chưa có dữ liệu khách hàng nào được gửi cho các bên này.

## 1. Các bên xử lý thứ cấp

1.1 Danh sách.

| Nhà cung cấp | Làm gì | Khi nào nhận dữ liệu | Dữ liệu | Nơi xử lý | Thỏa thuận bảo vệ dữ liệu |
|---|---|---|---|---|---|
| Amazon Web Services | máy chủ, cơ sở dữ liệu, lưu trữ tệp, sao lưu | hệ thống thật theo kế hoạch; chưa dùng cho dữ liệu khách hàng | Bằng chứng kiểm thử và dữ liệu tài khoản | Singapore | chưa ký |
| Anthropic | mô hình AI để soạn ca kiểm thử và đề xuất sửa kiểm thử | chỉ sau khi tổ chức bật AI; chưa hoạt động | văn bản đã che từ yêu cầu phần mềm, ca kiểm thử, ghi chú và ngữ cảnh lỗi | Hoa Kỳ | chưa ký |
| Resend | gửi thư mời, thư đăng nhập và thư thông báo | chỉ khi bật chức năng gửi thư | địa chỉ người nhận, nội dung thư, sự kiện gửi thư | cần xác nhận ⚠️ | chưa ký |
| Google | đăng nhập (cũng dùng cho nhân viên đăng nhập) | khi bạn đăng nhập bằng Google | thư điện tử, mã định danh tài khoản, tên hiển thị | cần xác nhận ⚠️ | chưa ký |
| Microsoft | đăng nhập bằng tài khoản công việc, chỉ khi được bật | khi bạn đăng nhập bằng Microsoft | thư điện tử, mã định danh tài khoản, tên hiển thị | cần xác nhận ⚠️ | chưa ký |

1.2 Google xác định danh tính của bạn theo điều khoản riêng của Google. Google có thể là bên kiểm soát độc lập chứ không phải bên xử lý thứ cấp `[INFERENCE]`. [COUNSEL Q3]

1.3 Không dùng dịch vụ phân tích, quảng cáo hay báo lỗi nào. Số liệu vận hành được thiết kế để gửi tới bộ thu thập do chúng tôi tự chạy.

1.4 "Chưa ký" nghĩa là chưa có thỏa thuận bảo vệ dữ liệu bằng văn bản với nhà cung cấp. Chúng tôi không đưa ra khẳng định nào về điều khoản công bố của họ. [COUNSEL Q13, Q25]

## 2. Dự kiến, chưa chọn

2.1 Đơn vị lưu trữ tại Việt Nam cho bản sao dữ liệu tài khoản: chưa chọn, chưa xây dựng. [COUNSEL Q16, Q30]

2.2 Nhà cung cấp xác thực số điện thoại cho đăng ký công khai: chưa chọn. Bên này sẽ nhận số điện thoại và được bổ sung vào danh sách theo Điều 4 trước khi sử dụng. [COUNSEL Q30]

## 3. Không dùng cho dữ liệu khách hàng

3.1 Cloudflare: chỉ dùng để truy cập bản triển khai xem thử qua đường hầm. Bản triển khai này không được chứa dữ liệu khách hàng. Đã được dùng với một máy chủ xem thử.

## 4. Thay đổi danh sách

4.1 Chúng tôi báo trước 30 ngày bằng thư điện tử và trên trang này trước khi bổ sung hoặc thay thế bên xử lý thứ cấp. Bạn có quyền phản đối trong 30 ngày đó (thỏa thuận xử lý dữ liệu, khoản 9.2 đến 9.4). [COUNSEL Q13]

4.2 Mỗi thay đổi có số phiên bản và ngày áp dụng mới trong nhật ký thay đổi. Các phiên bản cũ vẫn được giữ để tra cứu.

4.3 Câu hỏi gửi tới: [[PRIVACY_EMAIL]].
