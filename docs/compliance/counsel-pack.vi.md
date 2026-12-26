# Bộ hồ sơ gửi luật sư: Evidgate

**Văn bản này là bản nháp và chưa có hiệu lực.** Phải được luật sư Việt Nam phê duyệt trước khi sử dụng.

| Mục | Nội dung |
|---|---|
| Phiên bản | 0.1.0 |
| Trạng thái | draft (bản nháp) |
| Ngày | 2026-12-26 |
| Lưu ý | Đây không phải là tư vấn pháp lý. Chưa được luật sư rà soát. |

## Nhật ký thay đổi

| Phiên bản | Ngày | Thay đổi | Luật sư |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | Bản nháp đầu tiên: mô tả dịch vụ, danh sách tài liệu, câu hỏi Q1-Q36 kèm đề xuất trả lời. | chưa rà soát |

"Đề xuất" là ý của chúng tôi, không phải kết luận pháp lý. Chúng tôi đọc các văn bản ngày 2026-12-26. ⚠️ nghĩa là chưa kiểm chứng.

## 1. Hai câu hỏi quyết định việc có được mở đăng ký công khai

### Q30. Phạm vi: nghĩa vụ viễn thông và an ninh mạng có áp dụng không?

Evidgate là phần mềm cung cấp qua Internet (SaaS), xử lý, lưu trữ và truy xuất thông tin. Theo Luật Viễn thông 24/2023/QH15 Điều 3 khoản 11, đó là dấu hiệu của dịch vụ điện toán đám mây. Cục Viễn thông trả lời ngày 2026-09-27: theo Nghị định 163/2024/NĐ-CP Điều 5 khoản 2, đây là dịch vụ viễn thông giá trị gia tăng, xác định theo tính năng, không phân biệt IaaS, PaaS hay SaaS (https://mst.gov.vn/hoi-dap/dien-toan-dam-may-18189.htm). Chúng tôi chưa đọc Nghị định 163 ⚠️.

**Đề xuất:** có lẽ áp dụng Nghị định 333/2026/NĐ-CP Điều 16, 19, 20 và Luật Viễn thông Điều 29 khoản 2, Điều 41: đăng ký hoặc thông báo trước khi cung cấp; công bố chất lượng; xác thực người dùng khi đăng ký bằng số di động Việt Nam (không có thì số định danh cá nhân hoặc định danh điện tử); nhật ký gồm tài khoản, thời điểm đăng nhập và đăng xuất, IP, cổng nguồn, lưu ít nhất 12 tháng; bản lưu dữ liệu tại Việt Nam; quy trình trả lời công an. Các nghĩa vụ này nói về "doanh nghiệp".

Xin luật sư xác nhận, gồm cả: (a) nghĩa vụ nào bắt buộc ngay khi đăng ký; (b) người chưa lập doanh nghiệp có được cung cấp không; (c) Điều 16 khoản 2 có bắt buộc xác thực điện thoại cho một công cụ kiểm thử phần mềm không; (d) Evidgate có thuộc trường hợp miễn giấy phép, đăng ký, thông báo tại khoản 3 Điều 42 Luật Viễn thông không?

### Q33. Dùng thử miễn phí: giới hạn khoảng 100 người, không bán gì, có thể thu phí về sau. Nghĩa vụ nào áp dụng?

**Đề xuất:**
- Luật Bảo vệ dữ liệu cá nhân 91/2025/QH15 và Nghị định 356/2025/NĐ-CP: áp dụng như nhau, không phụ thuộc giá.
- Luật Viễn thông Điều 10 khoản 1 điểm a định nghĩa kinh doanh dịch vụ viễn thông là cung cấp "nhằm mục đích sinh lợi". Bản dùng thử miễn phí có thể nằm ngoài, nhưng nếu nhằm dẫn tới gói trả phí thì có thể không.
- Nghị định 333: chúng tôi không tìm thấy ngoại lệ cho dịch vụ miễn phí.
- Luật Thương mại điện tử 122/2025/QH15 Điều 14 khoản 1: chỉ đặt ra thông báo khi có chức năng đặt hàng trực tuyến (xem Q28).

Đến khi có trả lời Q30 và Q33, chúng tôi không mở đăng ký công khai.

## 2. Evidgate là gì (một trang)

- Công cụ cho nhóm kiểm thử phần mềm: viết yêu cầu, AI soạn nháp ca kiểm thử để người duyệt, chạy kiểm thử thủ công, xem báo cáo. Chạy kiểm thử tự động do Evidgate vận hành sẽ làm sau.
- Người dùng dự kiến: cá nhân tự đăng ký qua quảng cáo trên mạng xã hội, đăng nhập bằng Google (hoặc Microsoft), chấp nhận điều khoản bằng cách bấm đồng ý. Người dùng ở Việt Nam.
- Chưa có công ty. Giả định: công ty TNHH một thành viên, tên [[COMPANY_NAME]]. Chưa có người phụ trách bảo vệ dữ liệu, chưa có email liên hệ, chưa có khách hàng.
- Chủ dự án dự định tự đảm nhiệm bảo vệ dữ liệu sau khi đào tạo; việc đáp ứng điều kiện tại Điều 13 Nghị định 356 cần được xác nhận. Hồ sơ chứng minh được gửi riêng cho luật sư.
- Hạ tầng dự kiến: AWS Singapore (đã có tài khoản, từng chạy một máy chủ xem thử, hiện đang dừng; chưa có môi trường chính thức; chủ dự án cần xác nhận không có dữ liệu khách hàng trên máy chủ đó). AWS chưa có vùng tại Việt Nam. AI: Anthropic (Hoa Kỳ). Email: Resend.
- Dữ liệu: tài khoản (email, tên, mã định danh đăng nhập), IP và thông tin trình duyệt của phiên, nội dung người dùng nhập hoặc tải lên (có thể chứa dữ liệu của người khác). Chi tiết: `data-map.md`.
- Chưa làm: tự đăng ký, ghi nhận chấp nhận điều khoản, xóa tài khoản, tiếp nhận yêu cầu của chủ thể dữ liệu, xác thực điện thoại, bản lưu tại Việt Nam, mã hóa dữ liệu lưu trên môi trường thật, kiểm thử xâm nhập. Job xóa tệp theo hạn đang chạy thử (không xóa thật).

## 3. Danh sách tài liệu

| Tệp | Nội dung | Ngôn ngữ |
|---|---|---|
| `terms-of-service.vi.md`, `terms-of-service.md` | Điều khoản sử dụng | Việt, Anh |
| `privacy-notice.vi.md`, `privacy-notice.md` | Thông báo quyền riêng tư | Việt, Anh |
| `dpa-template.vi.md`, `dpa-template.md` | Thỏa thuận xử lý dữ liệu | Việt, Anh |
| `sub-processors.vi.md`, `sub-processors.md` | Danh sách bên xử lý thứ cấp | Việt, Anh |
| `pilot-agreement.vi.md`, `pilot-agreement.md` | Thỏa thuận thí điểm (tùy chọn) | Việt, Anh |
| `dpa-evidence.md` | Bằng chứng cho Phụ lục A của DPA và các điều kiện chưa đạt (nội bộ) | Anh |
| `data-map.md` | Bản đồ dữ liệu | Anh |
| `processing-impact-dossier.md` | Hồ sơ đánh giá tác động xử lý | Anh |
| `processing-impact-dossier-template.md` | Mẫu hồ sơ cho người dùng | Anh |
| `transfer-dossier-process.md` | Quy trình và nội dung hồ sơ chuyển xuyên biên giới | Anh |
| `consent-redaction-stance.md` | Lập trường về đồng ý và che dữ liệu | Anh |
| `legal-register.md` | Sổ nghĩa vụ pháp lý (nội bộ) | Anh |

## 4. Câu hỏi Q1-Q15

| Q | Câu hỏi | Đề xuất của chúng tôi | Điều khoản |
|---|---|---|---|
| Q1 | Số điều chúng tôi trích có khớp bản tiếng Việt chính thức của Luật 91/2025 không? Hiệu lực và chuyển tiếp? | Đã đối chiếu các điều được trích với bản công báo; hiệu lực 2026-01-01. Chưa rà soát quy định chuyển tiếp. | Luật 91/2025 Điều 2, 8, 9, 20, 21, 23, 37, 38 |
| Q2 | Nghị định 356/2025 có phải nghị định hướng dẫn không? Điều nào ràng buộc một SaaS nhỏ? | Có. Điều 5, 12, 13, 18, 19, 20, 28, 41. Chúng tôi mới đọc bản tiếng Anh không chính thức ⚠️; xin đối chiếu bản tiếng Việt. Chủ dự án có thể tự làm người phụ trách bảo vệ dữ liệu sau đào tạo? | Nghị định 356 |
| Q3 | Vai trò của Evidgate? Đồng ý thuộc về ai? | Bên kiểm soát với dữ liệu tài khoản; bên xử lý với nội dung kiểm thử; đồng ý cho người có dữ liệu trong nội dung thuộc người dùng (bên kiểm soát). | Luật 91 Điều 2, 9, 37 |
| Q4 | Nội dung tối thiểu của hợp đồng xử lý? Bấm đồng ý có hợp lệ? Bản tiếng Việt ưu tiên? | Theo dpa-template; bấm đồng ý có ghi nhận phiên bản, thời điểm. Bản tiếng Việt ưu tiên, trừ người tiêu dùng (xem Q24). Chúng tôi chưa rà soát Luật Giao dịch điện tử ⚠️. | Luật 91 Điều 37; Nghị định 356 Điều 7 |
| Q5 | Thử nghiệm chỉ gửi kết quả đã che: vẫn cần DPA trước lần tải đầu? | Có. Với đăng ký công khai, người dùng chấp nhận DPA trước khi tải lên. | Luật 91 Điều 37 khoản 2 |
| Q6 | Có phải dữ liệu cá nhân: IP trong bộ nhớ; mã giả của chủ thể trong nhật ký sau khi xóa hồ sơ; mã tổ chức và hàm băm; kết quả đã che? | IP và kết quả đã che: coi là dữ liệu cá nhân. Mã giả không còn cách liên kết: không. Mã tổ chức: không, trừ khi tổ chức là một người. | Luật 91 Điều 2, 14 khoản 6 |
| Q7 | Việc nào là chuyển xuyên biên giới? Người tự đăng ký có thuộc ngoại lệ tự chuyển dữ liệu của mình? | Lưu ở Singapore, sao lưu nước ngoài, gửi cho AI ở Hoa Kỳ: có. Quản trị từ nước ngoài và nhà cung cấp vốn nước ngoài tại Việt Nam: chưa rõ. Không dựa vào ngoại lệ. | Luật 91 Điều 20 khoản 1, khoản 6 điểm c |
| Q8 | Ai nộp hồ sơ chuyển; khi nào tính 60 ngày; một hồ sơ hay theo từng khách? | Chúng tôi nộp một hồ sơ cho mọi luồng; 60 ngày từ lần chuyển đầu tiên; lập một lần rồi cập nhật. | Luật 91 Điều 20 khoản 2, 3; Nghị định 356 Điều 18 |
| Q9 | Bên xử lý phải lập, lưu hay nộp gì? Mẫu của chúng tôi giúp người dùng được không? Cá nhân chỉ gửi dữ liệu bịa có phải lập? | Bên xử lý lập và lưu theo thỏa thuận; chúng tôi nộp hồ sơ cho phần kiểm soát. Mẫu chỉ hỗ trợ. Dữ liệu bịa: không cần. | Luật 91 Điều 21 khoản 1, 3; Nghị định 356 Điều 19 |
| Q10 | Quyền của chủ thể, thời hạn, khi nào tính, bên xử lý chuyển tiếp ra sao, xác minh danh tính thế nào? | Theo thời hạn Nghị định 356 Điều 5; tính từ khi bên kiểm soát nhận; bên xử lý chuyển trong 1 ngày làm việc; xác minh qua email tài khoản. | Nghị định 356 Điều 5 |
| Q11 | Hồ sơ yêu cầu lưu bao lâu; bên xử lý có được giữ? | Chỉ giữ mã yêu cầu, kết quả, mã phiếu, không có dữ liệu cá nhân; đề xuất 12 tháng (chưa quyết). | Luật 91 Điều 37 |
| Q12 | Đồng hồ 72 giờ của ai; thời hạn bên xử lý báo bên kiểm soát; 4 giờ có hợp lý? | 72 giờ là của bên kiểm soát, với vi phạm thuộc loại nêu ở khoản 1. Bên xử lý báo "kịp thời": hợp đồng ghi tối đa 24 giờ; mục tiêu nội bộ 4 giờ sau khi xác nhận. | Luật 91 Điều 23; Nghị định 356 Điều 28 |
| Q13 | Có cần chấp thuận trước cho bên xử lý thứ cấp? 30 ngày phản đối và quyền chấm dứt có đủ? | Chấp thuận chung, báo trước 30 ngày, được phản đối. | Nghị định 356 Điều 12 khoản 3 điểm b; Luật 91 Điều 37 |
| Q14 | Thời hạn tối thiểu/tối đa cho nhật ký, vết kiểm toán, sao lưu, xóa? Sao lưu hết hạn sau 30 ngày có đáp ứng yêu cầu xóa? | Tối thiểu: nhật ký 12 tháng, dữ liệu tài khoản 24 tháng theo yêu cầu (nếu áp dụng). Sao lưu tự hết hạn sau 30 ngày được coi là xóa. | Nghị định 333 Điều 16 khoản 6, 20; Luật 91 Điều 14 |
| Q15 | Khung phạt áp dụng theo lần hay theo năm; có giảm cho doanh nghiệp nhỏ? | Trần: 5% doanh thu năm trước (chuyển xuyên biên giới), 3 tỷ đồng (vi phạm khác), 10 lần khoản thu (mua bán dữ liệu), cá nhân bằng một nửa. Chưa đọc Nghị định 330 ⚠️. | Luật 91 Điều 8 |

## 5. Câu hỏi Q16-Q29, Q31, Q32, Q34-Q36

| Q | Câu hỏi | Đề xuất của chúng tôi | Điều khoản |
|---|---|---|---|
| Q16 | Sản xuất ở Singapore, có bản sao tại Việt Nam, đủ cho Điều 19 không? | Đủ: khoản 5 cho doanh nghiệp tự chọn hình thức lưu; bản sao định kỳ gồm dữ liệu ở khoản 1. | Nghị định 333 Điều 19 |
| Q17 | Thời hạn 24/12 tháng và yêu cầu xóa mâu thuẫn thế nào? | Xóa nội dung theo yêu cầu; giữ dữ liệu bắt buộc trong kho hạn chế truy cập đến hết hạn, và báo cho người yêu cầu. | Nghị định 333 Điều 20; Luật 91 Điều 14 khoản 2, 5 |
| Q18 | Lưu IP đăng nhập thế nào? | Lưu IP, cổng nguồn, giờ đăng nhập/đăng xuất 12 tháng; hạn chế truy cập. Hiện chỉ lưu IP phiên, xóa sau 30 ngày. | Nghị định 333 Điều 16 khoản 6, Điều 19 |
| Q19 | Thời hạn 24 giờ (3 giờ khẩn) với công an có áp dụng cho công cụ B2B? Một người làm được không? | Áp dụng; một quy trình đơn giản qua [[SECURITY_EMAIL]]. | Luật 116/2025 Điều 25; Nghị định 333 Điều 16 |
| Q20 | Doanh nghiệp siêu nhỏ có được miễn hồ sơ và người phụ trách không, khi cung cấp dịch vụ xử lý dữ liệu? | Không được miễn. | Luật 91 Điều 38; Nghị định 356 Điều 41 |
| Q21 | Phân loại rủi ro AI; có phải gắn nhãn? | Rủi ro thấp; bản nháp nội bộ không cần nhãn; vẫn cho người dùng biết đang dùng AI. | Luật 134/2025 Điều 9-11; Nghị định 142/2026 Điều 6, 9, 16, 18 |
| Q22 | Website cung cấp dịch vụ theo hợp đồng hoặc tự đăng ký có phải thông báo theo luật thương mại điện tử? | Chỉ khi có chức năng đặt hàng trực tuyến và là hoạt động thương mại; thông báo trước khi bán gói trả phí. | Luật 122/2025 Điều 3, 14 |
| Q23 | Giới hạn trách nhiệm và loại trừ cho bản dùng thử miễn phí có hiệu lực? | Trần [[LIABILITY_CAP]], chỉ trong phạm vi luật cho phép; không loại trừ trách nhiệm luật buộc, nhất là với người tiêu dùng. | Luật 19/2023 Điều 25 |
| Q24 | Bấm đồng ý hợp lệ không; bản tiếng Việt ưu tiên? | Hợp lệ nếu chứng minh được; tiếng Việt ưu tiên trừ người tiêu dùng (bản có lợi hơn cho họ được áp dụng). | Luật 19/2023 Điều 23 khoản 2; Luật 122/2025 Điều 11 |
| Q25 | AI ở Hoa Kỳ: hồ sơ chuyển khi khách chỉ được gửi dữ liệu thử? Chưa có DPA với nhà cung cấp có chấp nhận được? | Vẫn đưa vào hồ sơ; ký DPA của nhà cung cấp trước lần gọi đầu (yêu cầu nội bộ hiện không bắt buộc). | Luật 91 Điều 20, 37 |
| Q26 | Cá nhân có được ký thỏa thuận thí điểm miễn phí trước khi lập công ty? | Không nên; chờ lập công ty. Người chưa lập doanh nghiệp chịu trách nhiệm bằng tài sản riêng. | Bộ luật Dân sự ⚠️ chưa rà soát |
| Q27 | Người kiểm thử/lập trình viên tự đăng ký có phải người tiêu dùng? | Coi là người tiêu dùng, kể cả khi dùng cho công việc, cho an toàn. | Luật 19/2023 Điều 3 khoản 1 |
| Q28 | Dịch vụ miễn phí có phải thương mại điện tử; khi nào thông báo? | Chưa phải khi không bán gì; thông báo trước khi thu phí. | Luật 122/2025 Điều 3, 14 khoản 1 |
| Q29 | Bằng chứng chấp nhận điều khoản gồm gì? Điều 38 khoản 2 đòi tên, địa chỉ, điện thoại, Google không cung cấp địa chỉ, điện thoại. | Lưu phiên bản, mã băm, thời điểm, tài khoản, IP; cho tải bản đã chấp nhận; hỏi thêm họ tên và điện thoại khi đăng ký. | Luật 19/2023 Điều 26, 38; Luật 122/2025 Điều 16 |
| Q31 | Bật AI cần hai người (người duyệt khác người yêu cầu); riêng tổ chức chỉ có một thành viên đang hoạt động thì người đó được tự duyệt. Một người tự đồng ý như vậy có được không? | Được, khi tài khoản chỉ có một người và là chính chủ dữ liệu; cần sửa sản phẩm. | Luật 91 Điều 9, 20 |
| Q32 | Độ tuổi tối thiểu? | 18 tuổi trở lên. | Luật 91 (trẻ em) ⚠️ chưa rà soát |
| Q34 | Căn cứ xử lý theo Điều 19 cho từng mục đích có đúng không, gồm cả dữ liệu của người đăng nhập bị từ chối? Đồng ý trước cho việc truy cập nội dung khi xử lý sự cố an ninh (điều khoản 9.7) có hợp lệ không? | Hợp đồng cho tài khoản; bảo vệ quyền, lợi ích hợp pháp cho an ninh; nghĩa vụ pháp luật cho nhật ký. | Luật 91 Điều 9, 19 |
| Q35 | Chọn tòa án hay trọng tài, và điều khoản này có giới hạn quyền của người tiêu dùng không? | Tòa án; người tiêu dùng giữ mọi phương thức khác. | Luật 19/2023 Điều 25 khoản 2 |
| Q36 | Sửa điều khoản khi người dùng không chấp nhận lại: được chấm dứt sau 30 ngày không? | Được, nếu báo trước và cho xuất dữ liệu. | Luật 19/2023 Điều 25 khoản 3, 4 |
