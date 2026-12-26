# Thỏa thuận thí điểm Evidgate (tùy chọn, dành cho công ty)

**Văn bản này là bản nháp và chưa có hiệu lực.** Phải được luật sư Việt Nam phê duyệt trước khi sử dụng.

Phiên bản 0.1.0 · Trạng thái: bản nháp (draft) · Ngày 2026-12-26

Đây không phải là tư vấn pháp lý. Văn bản chưa được luật sư rà soát.

**Không được ký văn bản này trước khi [[COMPANY_NAME]] được đăng ký thành lập.**

Chỉ dùng khi một công ty muốn thí điểm. Cá nhân tự đăng ký chỉ cần điều khoản sử dụng.

Nhật ký thay đổi

| Phiên bản | Ngày | Thay đổi | Luật sư |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | Bản nháp đầu tiên để luật sư rà soát. | chưa rà soát |

## 1. Đơn đăng ký thí điểm

1.1 Bên cung cấp ("Chúng tôi"): [[COMPANY_NAME]]; địa chỉ: [[COMPANY_ADDRESS]]; mã số thuế: [[TAX_CODE]]; đại diện: [[LEGAL_REP]]; điện thoại: [[SUPPORT_PHONE]]; thư điện tử: [[SUPPORT_EMAIL]].

1.2 Khách hàng:

| Nội dung | Điền |
|---|---|
| Tên công ty | ………… |
| Địa chỉ | ………… |
| Mã số thuế | ………… |
| Người đại diện, chức vụ | ………… |
| Trưởng nhóm kiểm thử ký phiếu nghiệm thu | ………… |
| Thư điện tử, điện thoại | ………… |
| Dự án và bộ kiểm thử đưa vào thí điểm | ………… |
| Ngày bắt đầu | ………… |

1.3 Điều khoản sử dụng Evidgate là một phần của thỏa thuận này. Nếu khác nhau, thỏa thuận này được áp dụng.

## 2. Phạm vi

2.1 Khách hàng dùng Dịch vụ cho dự án nêu tại Điều 1.2: quản lý ca kiểm thử, chạy thủ công, báo cáo và, nếu chọn, gửi kết quả kiểm thử tự động từ hệ thống CI của mình.

2.2 Tính năng AI tắt theo mặc định và chỉ bật theo Điều 8 của điều khoản sử dụng.

## 3. Thời hạn

3.1 Thỏa thuận có hiệu lực từ ngày hai bên ký.

3.2 Kỳ đánh giá là 04 tuần kể từ lần chạy đầu tiên được tiếp nhận. Hai bên có thể gia hạn bằng văn bản.

## 4. Phí

4.1 Thí điểm không thu phí. Giá sau thí điểm, nếu có, chỉ áp dụng khi hai bên thỏa thuận bằng văn bản.

## 5. Tiêu chí đánh giá thành công

5.1 Các tiêu chí dưới đây dùng để đánh giá thí điểm. Đây không phải cam kết hoặc bảo đảm về chất lượng của Dịch vụ. Tiêu chí về dữ liệu CI chỉ áp dụng khi Khách hàng gửi kết quả CI.

| Tiêu chí | Mục tiêu | Cách đo |
|---|---|---|
| Đầy đủ dữ liệu tiếp nhận | Ít nhất 95% lần chạy CI kết thúc ở trạng thái đầy đủ hoặc thiếu có giải thích; không lần chạy nào bị mất mà không báo | Kết quả đối soát của Dịch vụ |
| Không "đạt" sai | Không quyết định "đạt" nào khi thiếu phần kết quả hoặc tệp bắt buộc | Rà soát các lần đánh giá |
| Quyết định hữu ích | Trưởng nhóm kiểm thử đồng ý với quyết định ở ít nhất 90% mẫu (20 lần chạy) | Mẫu được gán nhãn |
| Thời gian ra quyết định | 95% trường hợp dưới 60 giây sau khi lần chạy được chốt | Số đo của Dịch vụ |
| Thời gian phân loại lỗi | Trung vị thời gian từ lần chạy lỗi đến khi có nguyên nhân giảm ít nhất 30% so với mức trước đó của Khách hàng | So hai đợt làm việc trước và trong thí điểm |
| Nhận diện kiểm thử chập chờn | Ca chập chờn được liệt kê kèm số lần lặp; ít nhất 80% ca Khách hàng đã biết được đánh dấu | So với danh sách của Khách hàng |
| Muốn tiếp tục | Khách hàng đề nghị tiếp tục dùng sau kỳ đánh giá hoặc nêu mức giá sẵn sàng trả | Trao đổi được ghi lại |

5.2 Thí điểm được coi là đạt khi đạt cả bốn tiêu chí đầu và ít nhất hai trong ba tiêu chí sau.

5.3 Không đạt tiêu chí không làm phát sinh bồi thường hay nghĩa vụ trả phí.

## 6. Trách nhiệm của mỗi bên

6.1 Chúng tôi cung cấp Dịch vụ theo khả năng tốt nhất, hỗ trợ qua [[SUPPORT_EMAIL]] và không cam kết tỷ lệ thời gian hoạt động.

6.2 Khách hàng cử người phụ trách, cấu hình chính sách quyết định phát hành, tự quyết định việc phát hành và giữ bản gốc kết quả kiểm thử.

6.3 Khách hàng không gửi dữ liệu cá nhân thật, dữ liệu vận hành thật hoặc bí mật vào Dịch vụ.

## 7. Kết thúc thí điểm

7.1 Mỗi bên có thể chấm dứt bất cứ lúc nào bằng thông báo bằng văn bản, không mất phí.

7.2 Sau khi kết thúc, Khách hàng có 30 ngày để xuất hoặc yêu cầu cung cấp dữ liệu. Sau đó Chúng tôi xóa theo Điều 10 của điều khoản sử dụng, kể cả các ngoại lệ lưu giữ theo pháp luật.

## 8. Không bao gồm

8.1 Thí điểm không bao gồm:
- chạy kiểm thử trên máy chủ của Chúng tôi;
- tự áp dụng sửa đổi vào mã hoặc kiểm thử;
- cam kết thời gian hoạt động hoặc thời gian phản hồi cố định;
- cài đặt tại chỗ hoặc lưu toàn bộ dữ liệu tại Việt Nam;
- chứng nhận an toàn thông tin;
- tự động xóa dữ liệu khi hết hạn (chưa được bật);
- xuất toàn bộ không gian làm việc bằng một thao tác;
- phát triển tính năng riêng.

## 9. Dữ liệu cá nhân và bảo mật (Phụ lục A)

9.1 Phụ lục A là thỏa thuận xử lý dữ liệu lập theo mẫu `dpa-template.vi.md`. Phụ lục A phải được ký trước khi Khách hàng gửi bất kỳ dữ liệu nào có dữ liệu cá nhân, chậm nhất là trước lần tải lên đầu tiên.

9.2 Mỗi bên giữ bí mật thông tin không công khai của bên kia, chỉ dùng cho thỏa thuận này. Nghĩa vụ này không áp dụng cho thông tin đã công khai hợp pháp hoặc phải cung cấp theo pháp luật.

## 10. Trách nhiệm, tranh chấp và ngôn ngữ

10.1 Trách nhiệm theo Điều 13 của điều khoản sử dụng. [COUNSEL Q23]

10.2 Áp dụng pháp luật Việt Nam. Tranh chấp không thương lượng được sẽ giải quyết tại [[COURT_OR_ARBITRATION]].

10.3 Văn bản có bản tiếng Việt và tiếng Anh. Nếu khác nhau, bản tiếng Việt được áp dụng, trừ khi khách hàng là người tiêu dùng theo Luật số 19/2023/QH15; khi đó áp dụng bản có lợi hơn cho khách hàng. [COUNSEL Q24]

| | Chúng tôi | Khách hàng |
|---|---|---|
| Chữ ký | | |
| Họ tên | | |
| Chức vụ | | |
| Ngày | | |
