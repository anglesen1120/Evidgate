# Thỏa thuận xử lý dữ liệu cá nhân (DPA) - Evidgate

**Văn bản này là bản nháp và chưa có hiệu lực.** Phải được luật sư Việt Nam phê duyệt trước khi sử dụng.

- Phiên bản: 0.1.0
- Trạng thái (status): bản nháp
- Ngày: 2026-12-26
- Tài liệu này không phải là tư vấn pháp lý và chưa được luật sư rà soát. Đây là bản nháp để luật sư Việt Nam xem xét.
- Không được chấp nhận hoặc ký thỏa thuận này trước khi [[COMPANY_NAME]] được đăng ký thành lập. Trước thời điểm đó, không được nhận bất kỳ dữ liệu cá nhân nào theo thỏa thuận này.
- Bản tiếng Việt này là bản chính. Số điều khoản giống nhau giữa bản tiếng Việt và bản tiếng Anh (`dpa-template.md`).
- Hình thức chấp nhận: thỏa thuận này là phụ lục của Điều khoản sử dụng hoặc Thỏa thuận thí điểm. Khách hàng bấm đồng ý, cùng với Điều khoản, trước khi tài khoản được mở. Doanh nghiệp cũng có thể ký bản giấy (khối chữ ký ở cuối).

## Nhật ký thay đổi

| Phiên bản | Ngày | Thay đổi | Luật sư |
|---|---|---|---|
| 0.1.0 | 2026-12-26 | Bản nháp đầu tiên | chưa rà soát |

Nguồn pháp luật (đọc ngày 2026-12-26):

- Luật BVDLCN: [Luật số 91/2025/QH15 về bảo vệ dữ liệu cá nhân](https://congbao.cdnchinhphu.vn/CongBaoCP/VanBan/2025/6/45578/57730-1-2025971-97291-2025-qh15.pdf), hiệu lực từ 01/01/2026.
- Nghị định 356: [Nghị định số 356/2025/NĐ-CP](https://static3.luatvietnam.vn/uploaded/vietlawfile/2026/1/356_2025_nd_cp_160126121401.pdf) (chỉ đọc bản dịch tiếng Anh của LuatVietnam, không phải bản chính thức ⚠️; cần đối chiếu bản tiếng Việt).
- [Luật An ninh mạng số 116/2025/QH15](https://congbaocdn.chinhphu.vn/180507251028987904/2026/1/23/116signed-1769163678477753319408.pdf) và [Nghị định số 333/2026/NĐ-CP](https://congbaocdn.chinhphu.vn/180507251028987904/2026/9/4/470335-1787890927_v1_1788486330_signed.pdf).
- [Luật Viễn thông số 24/2023/QH15, khoản 10, 11 Điều 3: trả lời chính thức của Cục Viễn thông](https://mst.gov.vn/hoi-dap/dien-toan-dam-may-18189.htm) (đăng ngày 27/09/2026) nêu rằng việc xác định dịch vụ điện toán đám mây căn cứ vào tính năng, không phân biệt IaaS, PaaS hay SaaS.
- [Luật Bảo vệ quyền lợi người tiêu dùng số 19/2023/QH15](https://datafiles.chinhphu.vn/cpp/files/vbpq/2026/12/180-vbhn-vpqh.signed.pdf) (văn bản hợp nhất 180/VBHN-VPQH).
- [Luật Thương mại điện tử số 122/2025/QH15](https://congbaocdn.chinhphu.vn/180507251028987904/2026/1/27/122signed-17694826033991158478619.pdf).

Việc các quy định này áp dụng cho Evidgate theo đúng cách nêu trong thỏa thuận là cách hiểu của chúng tôi `[INFERENCE]`, cần luật sư xác nhận.

## 1. Các bên và định nghĩa

1.1 Thỏa thuận này được giao kết giữa cá nhân hoặc tổ chức đã mở tài khoản ("Khách hàng") và [[COMPANY_NAME]], địa chỉ [[COMPANY_ADDRESS]], mã số thuế [[TAX_CODE]], điện thoại [[SUPPORT_PHONE]], thư điện tử [[SUPPORT_EMAIL]], người đại diện [[LEGAL_REP]] ("Evidgate"). Khách hàng có thể là cá nhân hoặc doanh nghiệp. Cá nhân tự đăng ký được coi là người tiêu dùng `[INFERENCE]`. [COUNSEL Q27]

1.2 "Dữ liệu cá nhân", "xử lý", "bên kiểm soát", "bên xử lý" và "chủ thể dữ liệu" có nghĩa như trong Luật BVDLCN. "Điều khoản" là Điều khoản sử dụng hoặc Thỏa thuận thí điểm mà Khách hàng đã chấp nhận. "Dịch vụ" là dịch vụ Evidgate mô tả trong Điều khoản. "Bằng chứng kiểm thử" là mọi thứ Khách hàng hoặc hệ thống CI của Khách hàng gửi lên Dịch vụ, hoặc người dùng của Khách hàng nhập vào Dịch vụ: kết quả kiểm thử, nhật ký, dấu vết thực thi, ảnh chụp màn hình, ảnh chụp cấu trúc trang, video, nội dung yêu cầu HTTP, yêu cầu phần mềm, ca kiểm thử, ghi chú chạy kiểm thử thủ công, báo cáo lỗi và nội dung tương tự, dù được tải lên, gửi từ CI hay nhập trực tiếp trong Dịch vụ.

1.3 Thỏa thuận này có hiệu lực từ ngày [[EFFECTIVE_DATE]] hoặc từ ngày Khách hàng chấp nhận, tùy ngày nào muộn hơn. Evidgate không được nhận Bằng chứng kiểm thử từ Khách hàng khi Khách hàng chưa chấp nhận thỏa thuận này (khoản 2 điểm a Điều 37 Luật BVDLCN: bên xử lý chỉ được tiếp nhận dữ liệu cá nhân sau khi có hợp đồng). [COUNSEL Q4, Q5]

1.4 Khi đăng ký, Evidgate hiển thị thỏa thuận này trước khi chấp nhận, cho Khách hàng tải về bản đã chấp nhận và lưu phiên bản, thời điểm chấp nhận (Điều 26 và khoản 1 Điều 38 Luật Bảo vệ quyền lợi người tiêu dùng). Evidgate lưu hợp đồng đã giao kết khi hợp đồng còn hiệu lực và cung cấp bản sao trong 07 ngày làm việc kể từ khi nhận yêu cầu (khoản 2 Điều 26). Khi có chức năng đặt hàng trực tuyến, dữ liệu hợp đồng phải truy cập được ít nhất 03 năm, hoặc ít nhất 01 năm đối với doanh nghiệp siêu nhỏ (khoản 2 điểm b, c Điều 16 Luật Thương mại điện tử). [COUNSEL Q29]

## 2. Vai trò của các bên

2.1 Đối với Bằng chứng kiểm thử, Khách hàng là bên kiểm soát và Evidgate là bên xử lý dữ liệu cá nhân. [COUNSEL Q3]

2.2 Đối với dữ liệu tài khoản của chính Khách hàng (tên, thư điện tử, dữ liệu đăng nhập, dữ liệu phiên), Evidgate là bên kiểm soát. Việc xử lý đó được mô tả trong thông báo quyền riêng tư của Evidgate và không thuộc phạm vi thỏa thuận này. [COUNSEL Q3]

2.3 Nếu Khách hàng là cá nhân chỉ tải lên dữ liệu kiểm thử do mình tự nghĩ ra, thỏa thuận này vẫn áp dụng, phòng khi dữ liệu cá nhân thật vô tình lọt vào Bằng chứng kiểm thử. Nghĩa vụ của bên kiểm soát áp dụng cho cá nhân như vậy đến mức nào là câu hỏi dành cho luật sư. [COUNSEL Q3, Q27]

2.4 Người phụ trách bảo vệ dữ liệu cá nhân của Evidgate: [[DPO_NAME]], thư điện tử [[PRIVACY_EMAIL]] (Điều 12 khoản 2 điểm a và khoản 3 điểm a Nghị định 356).

## 3. Đối tượng, thời hạn và mục đích

3.1 Đối tượng: Evidgate tiếp nhận, lưu trữ, đọc, đánh giá và hiển thị Bằng chứng kiểm thử để Khách hàng thấy được mức độ đầy đủ của bằng chứng và quyết định phát hành cho các lần chạy kiểm thử.

3.2 Thời hạn: từ thời điểm bắt đầu tại khoản 1.3 cho đến khi Bằng chứng kiểm thử được xóa hoặc hoàn trả theo Điều 14.

3.3 Mục đích. Evidgate chỉ xử lý Bằng chứng kiểm thử để:
- lưu trữ và hiển thị cho người dùng của chính Khách hàng;
- đọc tệp, kiểm tra loại và kích thước, tính kết quả lần chạy và quyết định;
- lưu nhật ký kiểm toán về ai đã làm gì trong tổ chức của Khách hàng;
- gửi văn bản rút ra từ Bằng chứng kiểm thử cho nhà cung cấp AI, chỉ khi Khách hàng đã bật AI (khoản 15.5);
- hỗ trợ, chỉ theo quyền hỗ trợ do Khách hàng phê duyệt (khoản 7.2);
- giữ an toàn cho Dịch vụ, tìm và sửa lỗi.

3.4 Thao tác xử lý: thu nhận, lưu trữ, đọc, che các mẫu bí mật đã biết trước khi gọi AI, hiển thị, xuất dữ liệu, xóa.

## 4. Dữ liệu và chủ thể dữ liệu

4.1 Chủ thể dữ liệu: những người có thể có dữ liệu trong Bằng chứng kiểm thử, gồm nhân sự và người kiểm thử của Khách hàng, người dùng hoặc khách hàng của hệ thống được kiểm thử nếu dữ liệu của họ có trong dữ liệu kiểm thử.

4.2 Loại dữ liệu: bất cứ thứ gì Bằng chứng kiểm thử chứa. Evidgate không tìm dữ liệu cá nhân và không biết nội dung tệp. Dự kiến chỉ có dữ liệu cá nhân cơ bản, ví dụ tên, thư điện tử, số điện thoại, mã định danh hoặc địa chỉ IP trong dữ liệu kiểm thử. Khách hàng không được tải lên dữ liệu cá nhân nhạy cảm (khoản 3 Điều 2 Luật BVDLCN). [COUNSEL Q6]

4.3 Kết quả kiểm thử đã che thông tin có còn là dữ liệu cá nhân hay không là vấn đề chưa được làm rõ. [COUNSEL Q6]

## 5. Nghĩa vụ của Khách hàng

5.1 Khách hàng có căn cứ hợp pháp đối với Bằng chứng kiểm thử gửi lên, thực hiện việc thông báo và lấy sự đồng ý của chủ thể dữ liệu theo Luật BVDLCN (Điều 9; khoản 1 điểm a, b Điều 37). Nghĩa vụ về sự đồng ý thuộc về Khách hàng.

5.2 Khách hàng chỉ gửi dữ liệu kiểm thử hoặc dữ liệu môi trường tiền sản xuất (staging). Khách hàng không tải lên Dịch vụ dữ liệu vận hành thật hoặc dữ liệu cá nhân thật của khách hàng, người dùng hay nhân viên. Đây cũng là quy định của Điều khoản.

5.3 Trước khi tải lên, Khách hàng che, thay thế hoặc xóa dữ liệu cá nhân thật trong dữ liệu kiểm thử, ví dụ bằng tên và địa chỉ tự đặt. Evidgate che một số giá trị giống bí mật trong nhật ký của mình và trước khi gọi AI (Phụ lục A, mục A8 và A12). Evidgate không cam kết phát hiện dữ liệu cá nhân trong Bằng chứng kiểm thử, Khách hàng vẫn chịu trách nhiệm.

5.4 Nếu Khách hàng vi phạm khoản 5.2, Evidgate có thể ngừng xử lý và xóa các tệp liên quan, đồng thời thông báo cho Khách hàng. Khi đó Khách hàng thực hiện việc làm việc với chủ thể dữ liệu và cơ quan có thẩm quyền theo quy định. Nghĩa vụ của Evidgate theo thỏa thuận này vẫn tiếp tục.

5.5 Khách hàng đưa ra chỉ dẫn hợp pháp và trả lời yêu cầu của chủ thể dữ liệu về Bằng chứng kiểm thử (Điều 11).

5.6 Khách hàng chỉ dùng tính năng AI với dữ liệu được phép gửi cho nhà cung cấp AI và chỉ sau bước đồng ý bật AI của Dịch vụ (khoản 15.5).

## 6. Chỉ dẫn xử lý

6.1 Evidgate chỉ xử lý Bằng chứng kiểm thử theo chỉ dẫn bằng văn bản của Khách hàng: thỏa thuận này, Điều khoản và cách Khách hàng sử dụng Dịch vụ (ứng dụng web, API, dòng lệnh). Evidgate không dùng Bằng chứng kiểm thử cho mục đích riêng (khoản 2 điểm b Điều 37 Luật BVDLCN).

6.2 Evidgate thông báo cho Khách hàng nếu cho rằng một chỉ dẫn trái pháp luật và có thể tạm ngừng thực hiện chỉ dẫn đó đến khi Khách hàng xác nhận.

6.3 Evidgate không bán Bằng chứng kiểm thử và không chia sẻ, trừ với các bên xử lý thứ cấp tại Điều 9 và các trường hợp tại Điều 12.

## 7. Bảo mật thông tin

7.1 Mọi người tại Evidgate có thể tiếp cận Bằng chứng kiểm thử đều có nghĩa vụ bảo mật theo hợp đồng hoặc quan hệ lao động, chỉ được tiếp cận khi cần cho Dịch vụ. Nghĩa vụ này tiếp tục sau khi công việc kết thúc.

7.2 Qua sản phẩm, nhân viên Evidgate chỉ đọc được nội dung của một tổ chức khách hàng khi quyền hỗ trợ còn hiệu lực. Quản trị viên của tổ chức Khách hàng phê duyệt quyền này. Đối với Bằng chứng kiểm thử, quyền chỉ để đọc; quyền cũng có thể cho phép nhân viên đổi gói cước hoặc hạn mức sử dụng. Quyền có thời hạn và có thể thu hồi (Phụ lục A, mục A7). Không có quyền hỗ trợ, nhân viên chỉ xem được danh sách mã định danh tổ chức và trạng thái của tổ chức. Người vận hành máy chủ và cơ sở dữ liệu về mặt kỹ thuật có thể tiếp cận dữ liệu lưu trữ; họ chỉ làm vậy khi cần để vận hành Dịch vụ hoặc xử lý sự cố an ninh, và chịu nghĩa vụ tại khoản 7.1.

7.3 Evidgate không yêu cầu quyền truy cập vào hệ thống CI, kho mã nguồn hay hệ thống vận hành của Khách hàng.

## 8. Biện pháp bảo vệ

8.1 Evidgate áp dụng các biện pháp tại Phụ lục A. Phụ lục A chỉ liệt kê biện pháp đang có trong sản phẩm. Khi được yêu cầu, Evidgate đưa ra bằng chứng cho từng biện pháp.

8.2 Lưu trữ đám mây phải được mã hóa khi lưu và khi truyền, có kiểm soát truy cập chặt chẽ (khoản 4 Điều 12 Nghị định 356). Evidgate chỉ tiếp nhận Bằng chứng kiểm thử vào môi trường đã có mã hóa khi lưu và khi truyền và việc này đã được ghi nhận tại Phụ lục A. [COUNSEL Q2]

8.3 Evidgate rà soát, cập nhật biện pháp khi cần và không hạ thấp mức bảo vệ trong thời hạn thỏa thuận (khoản 1 điểm c, khoản 2 điểm c Điều 37 Luật BVDLCN).

8.4 Evidgate ngăn chặn việc thu thập trái phép dữ liệu cá nhân từ hệ thống của mình và phối hợp với Bộ Công an và cơ quan có thẩm quyền (khoản 2 điểm d, e Điều 37 Luật BVDLCN).

8.5 Mỗi năm một lần, Evidgate tự đánh giá việc tuân thủ quy định bảo vệ dữ liệu cá nhân và gửi bản tóm tắt ngắn cho Khách hàng khi được yêu cầu (khoản 3 điểm d Điều 12 Nghị định 356, nếu áp dụng cho Evidgate với tư cách nhà cung cấp dịch vụ điện toán đám mây). [COUNSEL Q2]

## 9. Bên xử lý thứ cấp

9.1 Khách hàng đồng ý chung để Evidgate sử dụng các bên xử lý thứ cấp nêu tại Phụ lục B và tại `sub-processors.vi.md` (danh sách có số phiên bản và ngày).

9.2 Evidgate thông báo trước 30 ngày khi bổ sung hoặc thay thế bên xử lý thứ cấp, bằng thư điện tử gửi tới địa chỉ tài khoản của Khách hàng và trên danh sách bên xử lý thứ cấp. [COUNSEL Q13]

9.3 Khách hàng có thể phản đối trong 30 ngày đó vì lý do hợp lý về bảo vệ dữ liệu. Trong khi phản đối chưa được giải quyết, Evidgate không gửi Bằng chứng kiểm thử của Khách hàng cho bên xử lý thứ cấp mới. Nếu không tìm được giải pháp trong 30 ngày kể từ khi phản đối, mỗi bên có quyền chấm dứt Dịch vụ hoặc phần bị ảnh hưởng và Điều 14 được áp dụng. Khi đó Khách hàng không phải trả phí cho việc chấm dứt và được hoàn lại khoản đã trả trước cho thời gian chưa sử dụng. [COUNSEL Q13]

9.4 Evidgate chỉ được thay thế bên xử lý thứ cấp mà không báo trước 30 ngày khi cần thiết để bảo vệ an toàn hoặc khi nhà cung cấp ngừng dịch vụ. Khi đó Evidgate thông báo sớm nhất có thể và khoản 9.3 vẫn áp dụng.

9.5 Evidgate yêu cầu mỗi bên xử lý thứ cấp tuân thủ quy định bảo vệ dữ liệu cá nhân (khoản 3 điểm b Điều 12 Nghị định 356) và chịu trách nhiệm trước Khách hàng về hành vi của bên đó (khoản 2 điểm d Điều 37 Luật BVDLCN). Phụ lục B ghi từng bên đã ký thỏa thuận bảo vệ dữ liệu bằng văn bản hay chưa. "Chưa ký" nghĩa là chưa có thỏa thuận; Evidgate dựa vào điều khoản công bố của nhà cung cấp và không đưa ra khẳng định nào về các điều khoản đó. [COUNSEL Q13, Q25]

## 10. Sự cố vi phạm dữ liệu cá nhân

10.1 Evidgate thông báo cho Khách hàng không chậm trễ và muộn nhất là 24 giờ kể từ khi Evidgate biết về sự cố vi phạm dữ liệu cá nhân ảnh hưởng đến Bằng chứng kiểm thử của Khách hàng (khoản 1 Điều 23 Luật BVDLCN: bên xử lý phải thông báo kịp thời cho bên kiểm soát). Nhờ vậy, Khách hàng còn phần lớn thời hạn 72 giờ để tự thông báo cho cơ quan chuyên trách (khoản 1 Điều 23). [COUNSEL Q12]

10.2 Thông báo gồm những gì Evidgate biết (khoản 1 Điều 28 Nghị định 356): diễn biến (thời gian, địa điểm, hành vi, các bên, loại và khối lượng dữ liệu); đầu mối người phụ trách bảo vệ dữ liệu; hậu quả có thể xảy ra; biện pháp đã thực hiện hoặc đề xuất. Nếu chưa đủ thông tin, Evidgate gửi thông báo theo từng phần.

10.3 Evidgate hỗ trợ Khách hàng lập biên bản về sự cố và thông báo cho cơ quan chuyên trách (khoản 2 Điều 23 Luật BVDLCN; khoản 2 Điều 28 Nghị định 356, Mẫu số 08), cung cấp mã định danh, thời điểm và nhật ký mà Evidgate có.

10.4 Khách hàng quyết định việc thông báo cho cơ quan chuyên trách và chủ thể dữ liệu. Evidgate chỉ tự thông báo cho cơ quan khi pháp luật yêu cầu Evidgate làm vậy.

10.5 Evidgate hành động ngay để ngăn chặn sự cố và giảm thiệt hại (khoản 4 Điều 23 Luật BVDLCN). Thông báo được gửi tới đầu mối an ninh mà Khách hàng cung cấp trong tài khoản hoặc trong khối chữ ký; nếu không có thì gửi tới thư điện tử của tài khoản. Evidgate có quy trình ứng phó sự cố bằng văn bản (Phụ lục A, mục A15).

## 11. Yêu cầu của chủ thể dữ liệu

11.1 Nếu chủ thể dữ liệu hỏi Evidgate về Bằng chứng kiểm thử, Evidgate không trả lời về nội dung mà chuyển yêu cầu cho Khách hàng trong 01 ngày làm việc. [COUNSEL Q10]

11.2 Evidgate hỗ trợ Khách hàng đáp ứng thời hạn tại Điều 5 Nghị định 356. Khách hàng trả lời chủ thể dữ liệu trong 02 ngày làm việc. Khi Khách hàng cần bên xử lý thực hiện, Khách hàng gửi chỉ dẫn bằng văn bản cho Evidgate trong 02 ngày làm việc, nêu ngày Khách hàng nhận yêu cầu. Evidgate thực hiện chỉ dẫn trong các thời hạn sau, tính từ ngày Khách hàng nhận yêu cầu của chủ thể dữ liệu:

| Yêu cầu | Thời hạn của Khách hàng | Thời hạn khi cần Evidgate (bên xử lý) thực hiện |
|---|---|---|
| rút lại sự đồng ý, hạn chế, phản đối | 15 ngày | 20 ngày |
| xem, chỉnh sửa, cung cấp | 10 ngày | 15 ngày đối với chỉnh sửa; 30 ngày đối với cung cấp |
| xóa | 20 ngày | 30 ngày |
| biện pháp bảo vệ khác | 15 ngày | 15 ngày |

[COUNSEL Q10]

11.3 Nghị định cho phép gia hạn một lần: 15 ngày đối với rút lại sự đồng ý, hạn chế, phản đối hoặc biện pháp bảo vệ; 10 ngày đối với xem hoặc chỉnh sửa; 20 ngày đối với xóa, cung cấp hoặc hạn chế. Khách hàng phải nêu lý do cho chủ thể dữ liệu. Evidgate báo sớm cho Khách hàng nếu cần thêm thời gian.

11.4 Việc xác minh danh tính và trả lời chủ thể dữ liệu là việc của Khách hàng. Evidgate thực hiện các thao tác này theo chỉ dẫn bằng văn bản của Khách hàng và có thể làm bằng tay.

11.5 Evidgate chỉ lưu mã yêu cầu, kết quả và số tham chiếu hỗ trợ, không chứa dữ liệu cá nhân. [COUNSEL Q11]

## 12. Yêu cầu của cơ quan có thẩm quyền

12.1 Nếu cơ quan công an hoặc cơ quan khác yêu cầu Evidgate cung cấp Bằng chứng kiểm thử, Evidgate kiểm tra yêu cầu là xác thực (bằng văn bản, thư điện tử, điện thoại hoặc hình thức khác đã được xác nhận), do cơ quan có thẩm quyền đưa ra và giới hạn trong phạm vi pháp luật yêu cầu. Evidgate báo cho Khách hàng trước và chỉ cung cấp phần bắt buộc, trừ khi pháp luật cấm báo cho Khách hàng. [COUNSEL Q19]

12.2 Nhiều khả năng Evidgate là dịch vụ điện toán đám mây, tức dịch vụ viễn thông giá trị gia tăng `[INFERENCE]`. Khi đó nhiều khả năng điểm a, b khoản 2 Điều 25 Luật An ninh mạng và Điều 16 Nghị định 333/2026/NĐ-CP được áp dụng: cung cấp thông tin người dùng cho lực lượng chuyên trách bảo vệ an ninh mạng trong 24 giờ kể từ khi có yêu cầu đã được xác nhận (03 giờ trong trường hợp khẩn cấp), ngăn chặn hoặc xóa trong 24 giờ (06 giờ). Evidgate khi đó có thể phải thực hiện mà không báo trước cho Khách hàng. [COUNSEL Q19, Q30]

12.3 Evidgate phối hợp với cơ quan có thẩm quyền về bảo vệ dữ liệu cá nhân (khoản 2 điểm e Điều 37 Luật BVDLCN) và thông báo cho Khách hàng trong phạm vi được phép.

## 13. Kiểm toán

13.1 Evidgate cung cấp cho Khách hàng thông tin cần thiết để kiểm tra việc thực hiện thỏa thuận này: Phụ lục A, bằng chứng cho từng biện pháp khi được yêu cầu, danh sách bên xử lý thứ cấp và bản tóm tắt tại khoản 8.5.

13.2 Đối với tài khoản không có gói trả phí hoặc thỏa thuận ký riêng, việc kiểm toán thực hiện bằng bảng câu hỏi bằng văn bản và tài liệu tại khoản 13.1, mỗi năm một lần. Đối với Khách hàng khác: Khách hàng được kiểm toán mỗi năm một lần hoặc sau một sự cố, báo trước 30 ngày, trong giờ làm việc, tự thực hiện hoặc qua bên kiểm toán độc lập có nghĩa vụ bảo mật. Kiểm toán không được tiếp cận dữ liệu của khách hàng khác. Trước hết dùng bảng câu hỏi bằng văn bản. Khách hàng chịu chi phí, trừ khi kiểm toán phát hiện Evidgate vi phạm nghiêm trọng.

13.3 Khách hàng có thể đọc nhật ký kiểm toán của tổ chức mình trong Dịch vụ (Phụ lục A, mục A5).

13.4 Evidgate hợp tác với hoạt động kiểm tra của cơ quan có thẩm quyền.

## 14. Xóa và hoàn trả dữ liệu

14.1 Khi Dịch vụ kết thúc hoặc khi Khách hàng yêu cầu bằng văn bản, Evidgate cung cấp Bằng chứng kiểm thử cho Khách hàng trong 30 ngày, ở định dạng mà Evidgate đang lưu. Nếu Dịch vụ không có chức năng tải toàn bộ, Evidgate xuất dữ liệu bằng tay.

14.2 Evidgate xóa Bằng chứng kiểm thử khỏi hệ thống đang vận hành trong 30 ngày kể từ khi hết thời hạn tại khoản 14.1, hoặc trong 30 ngày kể từ chỉ dẫn xóa của Khách hàng. Bản trong sao lưu tự hết hạn khi kết thúc chu kỳ sao lưu, chậm nhất thêm 30 ngày. Evidgate xác nhận bằng văn bản dữ liệu đã xóa và dữ liệu được giữ theo khoản 14.3. Văn bản xác nhận không bao giờ ghi "đã xóa ở mọi nơi". Evidgate có thể xóa bằng tay. [COUNSEL Q14, Q17]

14.3 Lưu giữ theo nghĩa vụ pháp lý. Evidgate giữ dữ liệu phải giữ theo luật hoặc theo lệnh của cơ quan có thẩm quyền, chỉ trong thời hạn đó, chỉ cho mục đích đó, rồi xóa. Bao gồm bản ghi về việc chấp nhận (khoản 1.4). Nhiều khả năng Nghị định 333/2026/NĐ-CP áp dụng cho Evidgate, cần luật sư xác nhận. Khi đó còn bao gồm: dữ liệu tài khoản nêu tại khoản 1 Điều 19 (khoản 1 Điều 20: ít nhất 24 tháng kể từ khi có yêu cầu) và nhật ký gồm tài khoản, thời gian đăng nhập, đăng xuất, địa chỉ IP và cổng nguồn (khoản 6 Điều 16, khoản 3 Điều 20: ít nhất 12 tháng). [COUNSEL Q16, Q17, Q18, Q30]

14.4 Bản ghi kiểm toán không bị xóa từng dòng. Bản ghi chỉ chứa mã định danh ẩn của người thực hiện, không chứa tên, thư điện tử hay địa chỉ IP. Bản ghi được giữ trong suốt thời gian Evidgate còn giữ nhật ký kiểm toán. [COUNSEL Q6, Q14]

## 15. Chuyển dữ liệu xuyên biên giới và nơi xử lý

15.1 Nơi xử lý. Evidgate dự kiến vận hành hệ thống thật trên Amazon Web Services, khu vực Singapore. Môi trường chính thức và bản sao tại Việt Nam mới ở mức dự kiến. Chi tiết tại Phụ lục C.

15.2 Bản sao tại Việt Nam. Khoản 1 và 2 Điều 19 Nghị định 333/2026/NĐ-CP yêu cầu doanh nghiệp trong nước cung cấp các dịch vụ này lưu trữ thông tin cá nhân và dữ liệu tài khoản của người dùng tại Việt Nam. Nhiều khả năng quy định này áp dụng cho Evidgate, cần luật sư xác nhận. Theo thiết kế thận trọng, Evidgate dự kiến giữ tại Việt Nam một bản sao định kỳ dữ liệu tài khoản được liệt kê, trong khi hệ thống chạy tại Singapore. Một bản sao như vậy có đủ hay không chưa được làm rõ. [COUNSEL Q16, Q30]

15.3 Hồ sơ chuyển dữ liệu. Việc lưu trữ hoặc xử lý dữ liệu trên nền tảng ngoài Việt Nam là chuyển dữ liệu cá nhân xuyên biên giới (khoản 1 Điều 20 Luật BVDLCN). Hồ sơ phải được nộp trong 60 ngày kể từ lần chuyển đầu tiên (khoản 2 Điều 20 Luật BVDLCN; khoản 4 Điều 18 Nghị định 356, Mẫu 01a/01b và Mẫu 09). Khách hàng cung cấp cho Evidgate thông tin cần cho hồ sơ. Evidgate dự kiến nộp một hồ sơ cho mọi luồng tại Phụ lục C; nếu Khách hàng cũng phải nộp, Evidgate cung cấp thông tin cần thiết. Quy định giảm nhẹ cho doanh nghiệp nhỏ không áp dụng cho việc nộp hồ sơ này. [COUNSEL Q8, Q20]

15.4 Evidgate không chuyển Bằng chứng kiểm thử sang quốc gia khác ngoài nội dung Phụ lục C. Chuyển sang quốc gia khác phải theo thủ tục tại Điều 9.

15.5 Nhà cung cấp AI. Văn bản rút ra từ Bằng chứng kiểm thử chỉ được gửi tới Anthropic (Hoa Kỳ) khi tổ chức của Khách hàng đã bật AI qua bước đồng ý của Dịch vụ. Bước này cần một thành viên đề nghị, một thành viên khác phê duyệt và xác nhận chỉ được gửi dữ liệu kiểm thử. Tổ chức chỉ có đúng một thành viên đang hoạt động thì thành viên đó được tự phê duyệt đề nghị của mình [COUNSEL Q31]. Việc chấp nhận thỏa thuận này không bật AI. AI mặc định tắt. Nhà cung cấp AI chưa được đưa vào vận hành. Phụ lục B cho biết đã ký thỏa thuận xử lý dữ liệu bằng văn bản với nhà cung cấp AI hay chưa. Evidgate cập nhật Phụ lục B trước lần gọi AI đầu tiên. [COUNSEL Q21, Q25]

## 16. Trách nhiệm

16.1 Trách nhiệm của mỗi bên theo thỏa thuận này theo Điều khoản, kể cả mức giới hạn [[LIABILITY_CAP]]. Không có nội dung nào trong thỏa thuận này hay Điều khoản hạn chế hoặc loại trừ trách nhiệm mà pháp luật không cho phép hạn chế, và không hạn chế quyền khiếu nại, khởi kiện của người tiêu dùng (khoản 1, 2 Điều 25 Luật Bảo vệ quyền lợi người tiêu dùng). Bên xử lý chịu trách nhiệm trước bên kiểm soát về thiệt hại do việc xử lý gây ra (khoản 2 điểm d Điều 37 Luật BVDLCN). [COUNSEL Q23]

16.2 Khách hàng chịu trách nhiệm về Bằng chứng kiểm thử tải lên trái khoản 5.2 và yêu cầu của chủ thể dữ liệu về dữ liệu đó, trong phạm vi pháp luật cho phép.

## 17. Thời hạn, thứ tự ưu tiên và ngôn ngữ

17.1 Thỏa thuận có hiệu lực trong thời gian Evidgate còn giữ Bằng chứng kiểm thử và chấm dứt khi Điều 14 được hoàn thành. Các điều khoản về bảo mật, trách nhiệm và xóa dữ liệu tiếp tục có hiệu lực.

17.2 Về dữ liệu cá nhân, thỏa thuận này được ưu tiên hơn Điều khoản. Pháp luật được ưu tiên hơn cả hai.

17.3 Ngôn ngữ. Bản tiếng Việt là bản chính. Nếu Khách hàng là người tiêu dùng và hai bản khác nhau, áp dụng bản có lợi hơn cho người tiêu dùng (khoản 2 Điều 23 Luật Bảo vệ quyền lợi người tiêu dùng). Đối với doanh nghiệp, bản tiếng Việt được ưu tiên. [COUNSEL Q24]

17.4 Chấp nhận. Khách hàng bấm đồng ý thỏa thuận này trước khi tài khoản được mở (khoản 4 Điều 11 Luật Thương mại điện tử). Khách hàng đọc được thỏa thuận trước khi đồng ý và lấy được bản sao. Nếu một điều khoản được hiểu theo hai cách, hiểu theo hướng có lợi cho người tiêu dùng (Điều 24 Luật Bảo vệ quyền lợi người tiêu dùng). [COUNSEL Q4, Q29, Q24]

17.5 Sửa đổi. Việc sửa đổi thỏa thuận này thực hiện theo Điều 14 của Điều khoản: thay đổi làm giảm quyền hoặc tăng nghĩa vụ của Khách hàng chỉ áp dụng khi Khách hàng chấp nhận. Phụ lục B và C thay đổi theo Điều 9.

17.6 Luật điều chỉnh: pháp luật Việt Nam. Giải quyết tranh chấp: [[COURT_OR_ARBITRATION]]. Người tiêu dùng còn có thể dùng các phương thức khác mà pháp luật cho phép (khoản 2 Điều 25 Luật Bảo vệ quyền lợi người tiêu dùng). [COUNSEL Q35]

## 18. Phụ lục A: Biện pháp bảo vệ

18.1 Các biện pháp đang có.

| Mã | Biện pháp |
|---|---|
| A1 | Cách ly dữ liệu giữa các tổ chức trong cơ sở dữ liệu: mọi bảng có dữ liệu tổ chức đều có chính sách bảo mật cấp dòng gắn với tổ chức; bước kiểm tra khi build từ chối bảng thiếu; chính sách được kiểm tra lại khi khởi động. |
| A2 | Bộ xử lý yêu cầu khai báo quyền cần có, trừ một số ít ngoại lệ được liệt kê (ví dụ tạo tổ chức hoặc truy cập bằng token); kiểm thử tự động báo lỗi nếu thiếu. |
| A3 | Đăng nhập bằng Google, và bằng Microsoft chỉ khi được bật, theo luồng mã ủy quyền có PKCE, state và nonce. |
| A4 | Phiên đăng nhập là tham chiếu không đọc được tới bản ghi trên máy chủ; cookie có tiền tố `__Host-`, HttpOnly, Secure, SameSite=Lax; có thời hạn không hoạt động và thời hạn tối đa; thao tác thay đổi cần mã chống giả mạo yêu cầu. |
| A5 | Nhật ký kiểm toán theo từng tổ chức, liên kết bằng chuỗi băm; tài khoản cơ sở dữ liệu của ứng dụng không sửa, xóa được dòng; có tác vụ kiểm tra chuỗi mỗi sáu giờ; tổ chức đọc được nhật ký của mình. |
| A6 | Bản ghi kiểm toán chứa mã người thực hiện không đọc được; bộ ghi từ chối các trường như thư điện tử, tên, địa chỉ IP và văn bản tự do. |
| A7 | Truy cập hỗ trợ: qua sản phẩm, nhân viên chỉ đọc được nội dung của tổ chức theo quyền do quản trị viên tổ chức phê duyệt; truy cập nội dung chỉ để đọc; quyền có hạn và thu hồi được. |
| A8 | Bí mật lấy từ bộ cung cấp bí mật, không từ tệp cấu hình; giá trị giống bí mật được che trong nhật ký; có bước kiểm tra từ chối bí mật ghi cứng trong kho mã. |
| A9 | Chính sách ứng dụng web: không chạy mã nội dòng, bật Trusted Types, không cho đóng khung. |
| A10 | Tải tệp: đường dẫn tải có chữ ký, hết hạn sau tối đa 900 giây; loại tệp khai báo được đối chiếu với các byte đầu của tệp; đọc XML không xử lý DTD. |
| A11 | Mã đăng nhập nạp dữ liệu (ingest token) chỉ được lưu dạng băm có khóa. |
| A12 | Ranh giới AI: mô hình chỉ nhận văn bản, không có công cụ hay quyền truy cập cơ sở dữ liệu; che bí mật trước khi gọi; câu trả lời phải đúng khuôn dạng cố định; AI cần tổ chức đồng ý bật và có hạn mức tín dụng. |
| A13 | Lỗi không được xử lý và lỗi do khung ứng dụng phát sinh được trả về bằng mã cố định và thông báo không chứa bí mật. |
| A14 | Kiểm tra thư viện phụ thuộc khi build: quét giấy phép, chặn lỗ hổng, danh mục thành phần (SBOM), ghim phiên bản công cụ CI. |
| A15 | Có quy trình ứng phó sự cố bằng văn bản. |
| A16 | Giới hạn kích thước và tần suất yêu cầu. |
| A17 | Tập lệnh khởi tạo cơ sở dữ liệu cho môi trường staging và sản xuất yêu cầu TLS tới cơ sở dữ liệu, trừ khi cấu hình khác. |

18.2 Chỉ các biện pháp tại 18.1 được cam kết. Evidgate không tiếp nhận Bằng chứng kiểm thử trước khi có mã hóa khi lưu và khi truyền, sao lưu và quy trình xóa, và các biện pháp này đã được bổ sung vào 18.1.

## 19. Phụ lục B: Bên xử lý thứ cấp

19.1 Danh sách đầy đủ có phiên bản và ngày: `sub-processors.vi.md`. Tóm tắt tại phiên bản 0.1.0:

| Bên xử lý thứ cấp | Chức năng | Nơi xử lý | Dữ liệu | Thỏa thuận dữ liệu |
|---|---|---|---|---|
| Amazon Web Services | máy chủ, cơ sở dữ liệu, lưu trữ tệp (dự kiến) | Singapore | Bằng chứng kiểm thử, dữ liệu tài khoản | chưa ký |
| Anthropic | mô hình AI, chỉ khi bật AI (chưa hoạt động) | Hoa Kỳ | văn bản đã che rút ra từ Bằng chứng kiểm thử | chưa ký |
| Resend | gửi thư điện tử (chỉ khi bật chức năng gửi thư) | theo nhà cung cấp, cần xác nhận | địa chỉ người nhận, nội dung thư | chưa ký |
| Google | đăng nhập | theo nhà cung cấp, cần xác nhận | danh tính đăng nhập | chưa ký |
| Microsoft | đăng nhập, chỉ khi được bật | theo nhà cung cấp, cần xác nhận | danh tính đăng nhập | chưa ký |

19.2 Thủ tục thay đổi: Điều 9.

19.3 Cloudflare chỉ dùng cho môi trường xem thử và không mang Bằng chứng kiểm thử của khách hàng. Bên này có trong `sub-processors.vi.md`.

## 20. Phụ lục C: Nơi xử lý và chuyển dữ liệu

20.1 Xử lý tại Singapore: toàn bộ xử lý của hệ thống thật (dự kiến). Xử lý tại Việt Nam: bản sao dữ liệu tài khoản được liệt kê (dự kiến). Xử lý tại Hoa Kỳ: lời gọi AI, chỉ khi bật AI.

20.2 Chỉ dẫn: Khách hàng chỉ dẫn Evidgate xử lý Bằng chứng kiểm thử tại các nơi này. Evidgate chuẩn bị thông tin cho hồ sơ chuyển dữ liệu (khoản 15.3).

20.3 Khách hàng không được gửi dữ liệu vận hành thật hoặc dữ liệu cá nhân thật (khoản 5.2). [COUNSEL Q25]

## Khối chữ ký (tùy chọn, dành cho doanh nghiệp)

| | Khách hàng | [[COMPANY_NAME]] |
|---|---|---|
| Họ tên | | [[LEGAL_REP]] |
| Chức vụ | | |
| Ngày | | [[EFFECTIVE_DATE]] |
| Đầu mối an ninh nhận thông báo sự cố | | [[SECURITY_EMAIL]] |
