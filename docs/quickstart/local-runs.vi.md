# Chạy test tại máy làm bằng chứng

`evidgate run` chạy test Playwright trên máy bạn và gửi kết quả lên Evidgate: tạo manifest đúng
bằng các test bạn chọn, tạo run, chạy test, gửi sự kiện và tệp đính kèm, rồi kết thúc run.

English: [local-runs.md](local-runs.md). Hợp đồng lệnh đầy đủ:
[`contracts/cli.md`](../../contracts/cli.md).

## Chuẩn bị

- Node.js 22 trở lên, và `@playwright/test` **1.63.0 trở lên** cài cạnh tệp cấu hình Playwright.
- CLI và `@evidgate/playwright-reporter`. Hai gói chưa được phát hành lên registry: build một bản
  checkout Evidgate (`npm ci && npm run build`), rồi trong dự án của bạn liên kết reporter bằng
  `npm link <checkout>/packages/adapter-playwright`. Reporter được liên kết sẽ ghi phiên bản
  Playwright của bản checkout, nên hãy để hai bên cùng phiên bản.
- Mỗi test được chọn phải mang `evidgate.id` của chính nó. Trong catalog, đó là
  **Định danh ổn định** của case, không phải **Mã ca kiểm thử**:

  ```ts
  test('đăng nhập', { annotation: { type: 'evidgate.id', description: '<uuid định danh ổn định>' } }, async () => {});
  ```

- Mã suite revision và mã environment revision của thứ bạn kiểm thử.
- Các biến môi trường:

  | Biến | Ý nghĩa |
  | --- | --- |
  | `EVIDGATE_API_URL` | Địa chỉ máy chủ (hoặc `--api-url`). |
  | `EVIDGATE_PROJECT` | Mã dự án (hoặc `--project`). |
  | `EVIDGATE_SPOOL_DIR` | Thư mục giữ kết quả cho tới khi máy chủ nhận được. Bắt buộc. |
  | `EVIDGATE_INGEST_TOKEN` | Token dùng để gửi run. |
  | `EVIDGATE_TARGET_ENV` | Tên môi trường đích trong manifest; mặc định `default`. |
  | `EVIDGATE_ATTACHMENT_DIRS` | Thư mục bổ sung được phép tải tệp đính kèm lên. |

## Chạy

```bash
evidgate run --suite-revision 11111111-1111-4111-8111-111111111111 --environment-revision-id 22222222-2222-4222-8222-222222222222
```

```bash
evidgate run --suite-revision 11111111-1111-4111-8111-111111111111 --environment-revision-id 22222222-2222-4222-8222-222222222222 --grep "đăng nhập" --playwright-project chromium --config e2e/playwright.config.ts --json
```

| Cờ | Ý nghĩa |
| --- | --- |
| `--suite-revision <uuid>` | Suite revision chứa các test. Bắt buộc. |
| `--environment-revision-id <uuid>` | Environment revision đang kiểm thử. Bắt buộc. |
| `--grep <regex>` | Chuyển nguyên văn cho Playwright. |
| `--script <uuid>` | Chạy các tệp spec mang mã script này. Lặp lại được. |
| `--playwright-project <tên>` | `--project` của Playwright. (`--project` là dự án Evidgate.) |
| `--config <đường dẫn>` | Tệp cấu hình Playwright hoặc thư mục chứa nó. Mặc định: thư mục hiện tại. |
| `--shard-max-duration <thời lượng>` | Giới hạn thời gian của shard (tùy chọn): số giây nguyên 60–86400, hoặc `<n>s`/`<n>m`/`<n>h` (`1m` đến `24h`). Ghi vào manifest dưới `shard_plan.shard_max_duration`. |
| `--json` | In một đối tượng JSON; đầu ra của reporter của bạn chuyển sang stderr. |

`--script` chọn một tệp spec khi một trong 20 dòng đầu của tệp là dòng đánh dấu:

```ts
// evidgate.script: 33333333-3333-4333-8333-333333333333
```

Mỗi tệp một dòng đánh dấu, mỗi mã script một tệp. Mọi mã `--script` đều phải khớp một tệp.

### Chạy một phần không phải là kết luận hồi quy

Manifest chỉ khai báo các test bạn chọn, nên máy chủ chỉ đánh giá các test đó. Một run hẹp có thể
đạt trong khi các test bạn bỏ ra đang lỗi. Đầu ra ghi `selected=N/M`, và thêm `(subset)` (JSON:
`"subset": true`) khi `N` nhỏ hơn `M` của suite. Đừng dùng run như vậy để duyệt bản phát hành.

### Đầu ra và mã thoát

```text
evidgate: run <id> tests=3 passed=2 failed=1 events=21 duplicates=0 artifacts=1 origin=local selected=3/3
```

`resumed` đứng trước `run` nghĩa là một lần gọi trước đã tạo run đó. Khóa JSON: `run_id`, `tests`,
`passed`, `failed`, `events`, `duplicates`, `artifacts`, `origin`, `resumed`, `selected`,
`planned`, `subset`.

- Mã thoát `0`: kết quả đã được gửi — **kể cả khi có test lỗi**. Mã thoát không phải kết quả test.
- Mã thoát `4`: run đã bị hủy trên máy chủ khi test đang chạy; test bị dừng và không gửi thêm gì.
- Mã thoát `5`: shard vượt quá giới hạn `shard_max_duration`; test bị dừng và kết quả đã ghi
  được gửi, kết thúc với `stopped_by: shard_timeout`.
- Mã thoát `3`: lệnh từ chối hoặc không gửi được; stderr có `evidgate: error <mã>: …`.

Run tại máy không gửi ref commit hay release. Run được tạo với `origin: local` và, với script đã
duyệt (bên dưới), kèm mã và hash của từng script đã chạy. Cả hai là lời khai của bạn: máy chủ lưu
lại và không xác minh thứ đã chạy trên máy bạn.

## Script đã duyệt

Tải các script Playwright đã duyệt của dự án vào một thư mục, bằng project API token có quyền
`authoring:read`:

```bash
EVIDGATE_API_TOKEN=... evidgate scripts pull --out e2e/approved
```

Lệnh ghi `<script_id>.spec.ts` cho từng script đã duyệt và danh sách `evidgate-scripts.json` (mã
script, tên tệp, hash nội dung). Không ghi gì nếu có bản tải nào không qua kiểm tra. Tệp bạn đã sửa
không bị ghi đè nếu không có `--force`; không tệp nào bị xóa, script không còn được duyệt bị bỏ khỏi
danh sách và được in ra. `--script <uuid>` (lặp được) chỉ tải các script đó và giữ các mục khác. Một
thư mục chứa tối đa 200 script. `--out` phải là thư mục đã có, không phải symlink.

Chặn Git đổi ký tự xuống dòng, nếu không hash sẽ lệch trên Windows: thêm dòng này vào
`.gitattributes` trong thư mục đó.

```text
*.spec.ts text eol=lf
```

Kiểm tra thư mục trước khi dùng, ví dụ trong CI (không cần token và không gọi mạng; địa chỉ và dự
án vẫn được đọc):

```bash
evidgate scripts verify --dir e2e/approved
```

Lệnh đạt, hoặc nêu từng tệp bị sửa, bị đổi ký tự xuống dòng, bị thiếu, hoặc mang dòng đánh dấu
script mà không có trong danh sách.

`evidgate run` đối chiếu từng tệp spec được chọn với danh sách trong cùng thư mục:

- có trong danh sách và khớp: run ghi lại mã và hash;
- có trong danh sách nhưng đã sửa: từ chối với `script_changed` hoặc `script_line_endings` trước khi
  Playwright chạy;
- không có trong danh sách nhưng mang dòng đánh dấu (bản nháp bạn đang sửa): vẫn chạy, không được
  ghi lại, và stderr in một dòng cho biết.

Với run CI do bạn tự tạo, `runs create` nhận cùng lời khai đó:

```bash
evidgate runs create --manifest-id <uuid> --manifest-hash sha256:<hex> --origin ci --scripts e2e/approved --idempotency-key "$CI_JOB_ID"
```

`--scripts` cần `--origin` và ghim **mọi** script trong danh sách, sau cùng các kiểm tra như
`scripts verify`; chỉ truyền cờ này khi job chạy đủ các script đó. Đặt `--idempotency-key` riêng cho
mỗi job CI, nếu không các run cùng manifest sẽ là một run.

## Tiến trình test thấy được gì

Test của bạn chạy với một danh sách biến ngắn: `PATH`, `HOME`, `USERPROFILE`, `LANG`, `LC_ALL`,
`TMPDIR`, `PLAYWRIGHT_BROWSERS_PATH`, `DISPLAY`, `WAYLAND_DISPLAY`, các biến hệ thống của Windows,
và các giá trị `EVIDGATE_*` mà reporter cần. **Không có token Evidgate nào**, và cũng không có biến
nào khác của bạn; token cũng không được gửi cho test qua IPC. Đây không phải sandbox: test chạy
dưới tài khoản của bạn, đọc được tệp của bạn, kể cả bộ nhớ đệm token, và biến môi trường của tiến
trình `evidgate run`, nên chỉ chạy test bạn tin tưởng. Hãy đặt thứ test cần trong cấu hình Playwright
(`webServer.env`, hoặc gán `process.env` ở đó).

Reporter riêng, `testDir`, `webServer` và đường dẫn tương đối hoạt động như khi chạy
`npx playwright test`. Không hỗ trợ cấu hình chia shard, cũng không hỗ trợ tùy chọn
`producer_id`/`run_id` tự đặt của reporter.

## Ảnh chụp, video và trace

Việc ghi hình theo **cấu hình Playwright của bạn**, không theo cài đặt của run. Loại mà run đã tắt
vẫn được ghi trên đĩa của bạn nhưng không được tải lên; lệnh sẽ in ra các loại đó. Không có nội
dung nào được che khỏi mã nguồn hay tệp đã ghi. Muốn không ghi gì, hãy tắt trong cấu hình:

```ts
export default defineConfig({ use: { screenshot: 'off', video: 'off', trace: 'off' } });
```

## Run bị gián đoạn

Kết quả được ghi vào spool trước khi gửi. Sau khi nhấn Ctrl-C, bị sập, mất mạng hay máy chủ lỗi,
**chạy lại đúng lệnh đó**: lệnh quay lại đúng run cũ, gửi phần đã ghi và không chạy test hai lần.
Nếu chưa ghi được gì, test sẽ chạy cho run đó.

- Khi còn kết quả chờ gửi, một lựa chọn khác (cờ khác) bị từ chối với `run_mismatch`. Nếu chưa ghi
  được gì, lệnh tạo run mới và máy chủ đóng run cũ khi hết hạn.
- Nếu global setup hoặc web server lỗi thì không có gì được ghi: sửa rồi chạy lại đúng lệnh.
 - Muốn bỏ một run dang dở, xóa tệp `pointer.json` được nêu trong lỗi. Máy chủ đóng run bị bỏ khi
   quá hạn.
 - Mỗi máy chủ và dự án chỉ chạy một `evidgate run` tại một thời điểm.

## Hủy và giới hạn thời gian của shard

Trong lúc `evidgate run` chạy test, lệnh hỏi `GET /v1/runs/{id}/decision` khoảng mỗi 10 giây.
`run_state: canceled` dừng tiến trình Playwright (SIGINT, sau 30 giây SIGKILL), đóng broker tải
tệp đính kèm, không gửi thêm gì, xóa tệp pointer và thoát `4`. Một lần hỏi lỗi, `5xx`, `429` hay
mất mạng không dừng run; `401`/`403` ngừng hỏi sau một dòng stderr.

Với `--shard-max-duration` (hoặc `shard_max_duration` trong manifest dùng cho `runs exec` bên
dưới), cùng cơ chế đó dừng tiến trình khi hết giờ, ghi `<spool_dir>/<run_id>/shard-1/stopped-by`
(`shard_timeout`, quyền 0600), gửi kết quả đã ghi, kết thúc với `stopped_by: shard_timeout` và
thoát `5`. Bộ đếm giờ chạy độc lập với việc hỏi máy chủ nên mất mạng không tắt được giới hạn.
Không có giới hạn thời gian thì chỉ có việc hỏi trạng thái hủy.

### Tự chạy một shard trong CI (`runs exec`)

Khi CI tự chạy lệnh chia shard thay vì `evidgate run`, bọc lệnh đó bằng `runs exec`. Hãy dùng
đúng tệp manifest đã đưa cho `manifests upload` và đã dùng để tạo run — CLI đọc tệp đó để biết
danh sách shard và giới hạn thời gian nhưng không thể chứng minh nó khớp với manifest đã tải lên
hay khai báo phía máy chủ; việc giữ cả hai từ cùng một lần build là của bạn.

```bash
evidgate runs exec --run "$run_id" --shard 1 --manifest evidgate-manifest.json -- npx playwright test --shard=1/4
```

Tiến trình con nhận biến môi trường của bạn như đang có, kể cả token Evidgate đặt ở đó
(`EVIDGATE_INGEST_TOKEN`; reporter cần nó), cộng `EVIDGATE_RUN_ID`, và không qua shell. CLI
không thêm token và không bao giờ in dòng lệnh, tham số hay giá trị biến môi trường. Không có
manifest (hoặc manifest không có `shard_max_duration`) thì đúng một dòng stderr báo không áp giới
hạn thời gian. Mã thoát là của tiến trình con, hoặc `128 + signal`; `4` khi bị hủy và `5` khi quá
giờ, sau khi ghi `<spool_dir>/<run_id>/shard-<n>/stopped-by`. `runs exec` không gửi và không kết
thúc: chạy `events send` rồi `runs finalize`; finalize đọc tệp đánh dấu, hoặc truyền
`--stopped-by shard_timeout`:

```bash
evidgate runs finalize --run "$run_id" --producer shard-1 --shard 1 --manifest-hash "$manifest_hash" --stopped-by shard_timeout
```

## Mã từ chối

| Mã | Ý nghĩa | Cách xử lý |
| --- | --- | --- |
| `usage` | Cờ không biết, bị lặp hoặc sai dạng. | Xem lại các cờ ở trên. |
| `missing_config` | Thiếu biến hoặc token bắt buộc. | Đặt đúng thứ thông báo nêu. |
| `invalid_config` | Giá trị không hợp lệ, không liệt kê được cấu hình Playwright, có `shard`, hoặc reporter ghi dưới producer id khác. | Sửa thứ thông báo nêu. |
| `shard_max_duration_invalid` | `--shard-max-duration` (hoặc `shard_max_duration` trong manifest) không phải số giây nguyên từ 60 đến 86400. | Truyền ví dụ `30m` hoặc `2h`. |
| `dev_token_refused` | Dùng token phát triển ngoài môi trường phát triển. | Dùng `EVIDGATE_INGEST_TOKEN`. |
| `exchange_failed` | Không đổi được token. | Kiểm tra token và dự án. |
| `token_cache_error` | Không dùng được bộ nhớ đệm token. | Kiểm tra quyền thư mục cache. |
| `transport` | Không kết nối được máy chủ. | Kiểm tra địa chỉ và mạng rồi thử lại. |
| `transport_failed` | Gửi sự kiện thất bại sau nhiều lần thử. | Chạy lại đúng lệnh. |
| `deadline_exceeded` | Gửi lâu hơn `EVIDGATE_SEND_DEADLINE`. | Chạy lại, hoặc tăng giới hạn. |
| `send_stopped` | Việc gửi bị dừng. | Chạy lại đúng lệnh. |
| `request_failed` | Máy chủ từ chối yêu cầu mà không kèm mã riêng. | Đọc thông báo và request id. |
| `request_too_large` | Yêu cầu vượt giới hạn kích thước. | Chọn ít test hơn. |
| `response_read_failed` | Không đọc được câu trả lời. | Chạy lại đúng lệnh. |
| `response_too_large` | Câu trả lời vượt giới hạn kích thước. | Kiểm tra địa chỉ có đúng là Evidgate. |
| `ack_mismatch` | Xác nhận của máy chủ không khớp nội dung đã gửi. | Chạy lại; báo lỗi nếu lặp lại. |
| `invalid_ack` | Xác nhận của máy chủ sai dạng. | Chạy lại; báo lỗi nếu lặp lại. |
| `config_missing` | Không tìm thấy cấu hình Playwright. | Chạy cạnh tệp cấu hình hoặc truyền `--config`. |
| `playwright_missing` | Thiếu Playwright hoặc reporter, hoặc Playwright cũ hơn 1.63.0. | Cài hoặc nâng cấp. |
| `script_not_selected` | Không test nào khớp, mã script không khớp tệp nào, hoặc dòng đánh dấu mơ hồ. | Sửa `--grep`, `--script` hoặc dòng đánh dấu. |
| `script_changed` | Script trong danh sách khác nội dung đã duyệt. | Khôi phục tệp, hoặc tải lại với `--force`. |
| `script_line_endings` | Script trong danh sách chỉ khác ở ký tự xuống dòng CRLF. | Thêm dòng `.gitattributes` ở trên rồi check out lại tệp. |
| `script_missing` | Thiếu tệp script có trong danh sách. | Tải lại. |
| `script_unlisted` | Tệp mang dòng đánh dấu script nhưng không có trong danh sách (`scripts verify`, `--scripts`). | Chuyển bản nháp đi nơi khác, hoặc tải script đã duyệt. Xóa tệp của script không còn được duyệt. |
| `script_unreadable` | Không đọc được thư mục script, hoặc một tệp script không có trong danh sách. | Kiểm tra quyền của thư mục và các tệp. |
| `script_list_invalid` | Thiếu hoặc hỏng `evidgate-scripts.json`. | Xóa tệp đó rồi tải lại. |
| `script_limit` | Quá 200 script. | Dùng `--script`, hoặc thu hẹp lựa chọn. |
| `script_download_invalid` | Bản tải không qua kiểm tra; không ghi gì. | Tải lại; báo lỗi nếu lặp lại. |
| `script_local_change` | `scripts pull` sẽ ghi đè tệp bạn đã sửa. | Chuyển tệp đi, hoặc dùng `--force`. |
| `manifest_invalid_local` | Các test được chọn không tạo được manifest, ví dụ test thiếu `evidgate.id`. | Sửa thứ thông báo nêu. |
| `manifest_plan_invalid` | Kế hoạch thực thi của suite không dùng được. | Kiểm tra suite revision. |
| `manifest_invalid` | Máy chủ từ chối manifest. | Đọc thông báo. |
| `manifest_too_large` | Manifest vượt giới hạn kích thước. | Chọn ít test hơn. |
| `run_not_created` | Câu trả lời khi tạo run không dùng được. | Chạy lại; báo lỗi nếu lặp lại. |
| `run_mismatch` | Run dang dở có kết quả của lựa chọn khác, hoặc máy chủ trả về run khác hay đã đóng. | Chạy với đúng cờ cũ, hoặc xóa tệp pointer được nêu. |
| `interrupted` | Bạn dừng run, hoặc tiến trình test bị tắt. | Chạy lại đúng lệnh. |
| `spool_missing` | Không ghi được kết quả test nào, ví dụ global setup hoặc web server lỗi. | Sửa lỗi Playwright ở trên rồi chạy lại. |
| `spool_corrupt` | Tệp spool bị hỏng. | Xóa spool của run đó rồi chạy lại. |
| `spool_locked` | Lệnh khác đang dùng spool. | Chờ lệnh đó xong. |
| `spool_unsafe_path` | Thư mục spool không an toàn để ghi. | Dùng thư mục chỉ bạn ghi được. |
| `spool_cap_exceeded` | Spool đã đầy. | Tăng `EVIDGATE_SPOOL_MAX_BYTES` hoặc dọn bớt. |
| `invalid_spool_id` | Mã run hoặc producer trong spool sai dạng. | Xóa spool của run đó. |
| `invalid_spool_input` | Không ghi được một giá trị vào spool. | Báo lỗi. |
| `invalid_spool_line` | Một dòng spool sai dạng. | Xóa spool của run đó. |
| `invalid_spool_max_bytes` | `EVIDGATE_SPOOL_MAX_BYTES` không phải số byte. | Sửa biến đó. |
| `envelope_invalid` | Sự kiện đã ghi không đúng schema. | Kiểm tra phiên bản reporter và CLI. |
| `event_too_large` | Một sự kiện vượt giới hạn kích thước. | Rút ngắn đầu ra của test. |
| `write_failed` | Không ghi được tệp tại máy. | Kiểm tra dung lượng đĩa và quyền. |
| `unsent_events` | Còn sự kiện chưa gửi nên run chưa được kết thúc. | Chạy lại đúng lệnh. |
| `run_closed` | Máy chủ đã đóng run. Pointer bị xóa. | Chạy lại để tạo run mới. |
| `unknown_execution_key` | Sự kiện nêu test mà manifest không khai báo. Spool được giữ lại. | Kiểm tra `EVIDGATE_TARGET_ENV` và tùy chọn reporter. |
| `internal_error` | Lỗi không mong đợi trong CLI. | Báo lỗi kèm đầu ra `--verbose`. |

Mã khác là mã của chính máy chủ, được in nguyên văn.

### Cảnh báo tệp đính kèm

Các cảnh báo này không đổi mã thoát; run được gửi mà thiếu tệp đó.

| Mã | Ý nghĩa |
| --- | --- |
| `capture_disabled` | Run đã tắt loại này. |
| `attachment_limit` | Quá nhiều tệp đính kèm trong một run. |
| `upload_path_refused` | Tệp nằm ngoài các thư mục cho phép. |
| `upload_too_large` | Tệp vượt giới hạn kích thước. |
| `upload_checksum_mismatch` | Tệp thay đổi trong lúc tải lên. |
| `upload_put_failed` | Tải lên kho lưu trữ thất bại. |
| `upload_failed` | Tải lên thất bại. |
| `upload_aborted` | Run dừng trước khi tải xong. |
| `upload_refused` | Yêu cầu nêu run hoặc producer khác. |
| `artifact_rejected` | Máy chủ từ chối tệp. |
| `attachment_upload_failed` | Một tệp đính kèm không gửi được; thông báo nêu lý do. |
