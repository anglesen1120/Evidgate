# Bắt đầu nhanh với pytest và JUnit XML

[English](pytest-junit.md)

Dành cho bộ test báo cáo kết quả qua file JUnit XML (`pytest --junitxml`) thay vì reporter Playwright.

## Điều kiện cần có

- Node.js 22 trở lên, CLI `evidgate` có trong `PATH`, `git`, `jq` và pytest.
- Ingest token của dự án, được tạo kèm quyền `case:write` và `suite:write`.
- Id của một environment revision. Quản trị viên tạo nó bằng
  `POST /v1/projects/{p}/environments/{e}/revisions` (cần quyền `environment:write`, ingest token không
  có quyền này).

```sh
export EVIDGATE_API_URL=https://evidgate.example.com
export EVIDGATE_PROJECT=my-project
export EVIDGATE_ENVIRONMENT_REVISION=<environment revision id>
# EVIDGATE_INGEST_TOKEN lấy từ kho secret được che của CI; không bao giờ ghi vào file.
```

## Gắn chú thích cho test

Mỗi file chỉ chứa một test và đặt tên file theo tên hàm test. `tests/test_capture_declined.py`:

```python
# evidgate.id: 11111111-1111-4111-8111-111111111111
def test_capture_declined():
    assert capture("declined") is False
```

Tạo mỗi id một lần (`python -c 'import uuid; print(uuid.uuid4())'`) rồi giữ nguyên. Nếu muốn đặt tên
file khác, hãy đặt tên case bằng tên hàm trong `tests/evidgate.cases.yaml` (bỏ dòng chú thích):

```yaml
version: 1
cases:
  - file: test_payments.py
    evidgate.id: 11111111-1111-4111-8111-111111111111
    name: test_capture_declined
```

Khai báo suite trong `evidgate.suites.yaml` ở thư mục gốc của repository:

```yaml
version: 1
suites:
  - slug: payments
    name: Payments
    members:
      - evidgate.id: 11111111-1111-4111-8111-111111111111
```

### Testcase được ghép với planned execution thế nào

Server so `classname` và `name` của testcase với tên case (`name` trong sidecar, nếu không có thì là tên
file bỏ phần mở rộng) và đường dẫn file. pytest ghi `classname` là đường dẫn module tính từ thư mục gốc
của pytest, vì vậy hãy chạy pytest và `catalog push` từ thư mục gốc của repository.

- Một file giữ một case (một `evidgate.id`), nên hiện chưa thể ghép theo tên đủ mọi test của một file
  có nhiều test.
- Test có tham số không ghép được theo tên hàm: pytest đặt tên mỗi lần chạy là `test_x[1]`.
- Chỉ kết quả ghép duy nhất mới được tính. Testcase không khớp gì thì không ghi kết quả: nó không bao
  giờ được tính là đạt, và lỗi của nó có thể không tới được gate, nên hãy để job thất bại theo mã thoát
  của pytest.
- Một thành viên trong kế hoạch không có kết quả làm run chưa đầy đủ: quyết định không bao giờ là PASS.

## Chạy

Chạy như một script `sh` từ thư mục gốc của repository. `APP_DIGEST` là digest của bản build mà test
chạy trên đó; hãy thay hai dòng đầu bằng bước build của bạn.

```sh
set -eu
test -f dist/app.whl
APP_DIGEST="sha256:$(sha256sum dist/app.whl | cut -d' ' -f1)"
COMMIT=$(git rev-parse HEAD)

evidgate auth login

evidgate catalog push --commit "$COMMIT" --json > push.json
SUITE_REVISION_ID=$(jq -r '.suites[] | select(.slug == "payments") | .suite_revision_id' push.json)

rm -f evidgate-manifest.json # lệnh build không bao giờ ghi đè file
evidgate manifests build --suite-revision "$SUITE_REVISION_ID" --all-members \
  --producer-kind pytest-junitxml --environment-revision-id "$EVIDGATE_ENVIRONMENT_REVISION" \
  --out evidgate-manifest.json --json > build.json

evidgate manifests upload --file evidgate-manifest.json --json > upload.json
MANIFEST_ID=$(jq -r .manifest_id upload.json)
MANIFEST_HASH=$(jq -r .manifest_hash upload.json)

evidgate runs create --manifest-id "$MANIFEST_ID" --manifest-hash "$MANIFEST_HASH" \
  --commit "$COMMIT" --component app="$APP_DIGEST" --origin ci --json > run.json
RUN_ID=$(jq -r .run_id run.json)

rm -f test-results/*.xml # every report in this directory is uploaded
pytest_status=0
pytest --junitxml=test-results/junit.xml || pytest_status=$?

# Đặt trước khi tải lên: lệnh tải lên tạo spool của producer mà `runs finalize` đọc.
export EVIDGATE_SPOOL_DIR="$PWD/.evidgate-spool"

# Một execution key chỉ giữ một file báo cáo: file thứ i của shard dùng key thứ i.
set -- test-results/*.xml
if [ ! -e "$1" ]; then
  echo "error: pytest wrote no report file: nothing was uploaded" >&2
  [ "$pytest_status" -eq 0 ] || exit "$pytest_status"
  exit 3
fi
planned=$(jq '.report_keys[] | select(.shard_id == "shard-1") | .execution_keys | length' build.json)
if [ "$#" -gt "$planned" ]; then
  echo "error: $# report files, but shard-1 plans only $planned tests: nothing was uploaded" >&2
  exit 3
fi
i=0
for report in "$@"; do
  key=$(jq -r --argjson i "$i" '.report_keys[] | select(.shard_id == "shard-1") | .execution_keys[$i]' build.json)
  evidgate artifacts upload --run "$RUN_ID" --file "$report" --kind raw_report --execution-key "$key"
  i=$((i + 1))
done
evidgate runs finalize --run "$RUN_ID" --producer shard-1 --shard 1 --manifest-hash "$MANIFEST_HASH"

gate_status=0
evidgate gate --run "$RUN_ID" --wait 5m || gate_status=$?
[ "$pytest_status" -eq 0 ] || exit "$pytest_status"
exit "$gate_status"
```

`gate` thoát với mã 0 khi PASS, 1 khi FAIL, 2 khi INCONCLUSIVE hoặc chưa có quyết định, và 3 khi lỗi.
Server đọc báo cáo ở nền sau khi tải lên; nếu nhận mã 2 ngay sau khi finalize, hãy chạy lại `gate`.

File tải lên phải nằm trong `./test-results` (hoặc `./playwright-report`, hoặc thư mục chỉ định bằng
`--dir`).

## Báo cáo và môi trường

- Execution key trong `report_keys` chỉ cho biết lượt tải lên thuộc shard và file báo cáo nào. Kết quả
  được ghép theo `evidgate.id` của chính từng test.
- Một execution key dành cho một file báo cáo. Hai file khác nhau không bao giờ dùng chung key: báo cáo
  đọc được tải lên sau, cùng key và cùng lần thử, sẽ thay thế báo cáo không đọc được tải lên trước và
  che mất nó. Chỉ bản sửa của chính file đó mới dùng lại key của nó.
- Script chia key theo thứ tự tên file, mỗi file một key, và dừng trước khi tải bất cứ gì nếu shard có
  nhiều file báo cáo hơn số test trong kế hoạch. Để có thêm báo cáo, ghi mỗi lần chạy pytest ra một file
  riêng `test-results/<tên>.xml`.
- Chỉ dùng một môi trường đích (mặc định là `default`): nếu có nhiều hơn, không tên testcase nào ghép
  được.
- Chạy lại script cho cùng commit và build sẽ nhận lại run đầu tiên, vì `runs create` suy
  Idempotency-Key từ các giá trị đó. Muốn có run mới cho cùng build, truyền
  `--idempotency-key <id job CI>` cho `runs create`.
