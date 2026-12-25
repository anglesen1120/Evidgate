# pytest and JUnit XML quickstart

[Tiếng Việt](pytest-junit.vi.md)

For tests that report through a JUnit XML file (`pytest --junitxml`) instead of the Playwright reporter.

## Prerequisites

- Node.js 22 or later, the `evidgate` CLI on `PATH`, `git`, `jq` and pytest.
- A project ingest token created with the `case:write` and `suite:write` scopes.
- An environment revision id. An administrator creates it with
  `POST /v1/projects/{p}/environments/{e}/revisions` (permission `environment:write`, which an ingest
  token does not have).

```sh
export EVIDGATE_API_URL=https://evidgate.example.com
export EVIDGATE_PROJECT=my-project
export EVIDGATE_ENVIRONMENT_REVISION=<environment revision id>
# EVIDGATE_INGEST_TOKEN comes from your CI's masked secret store; never write it in a file.
```

## Annotate the tests

Keep one test per file and name the file after the test function. `tests/test_capture_declined.py`:

```python
# evidgate.id: 11111111-1111-4111-8111-111111111111
def test_capture_declined():
    assert capture("declined") is False
```

Generate each id once (`python -c 'import uuid; print(uuid.uuid4())'`) and keep it. To use another
file name, give the case the function name in `tests/evidgate.cases.yaml` (leave the comment out):

```yaml
version: 1
cases:
  - file: test_payments.py
    evidgate.id: 11111111-1111-4111-8111-111111111111
    name: test_capture_declined
```

Declare the suite in `evidgate.suites.yaml` at the repository root:

```yaml
version: 1
suites:
  - slug: payments
    name: Payments
    members:
      - evidgate.id: 11111111-1111-4111-8111-111111111111
```

### How a testcase finds its planned execution

The server matches the testcase's `classname` and `name` against the case name (the sidecar `name`,
else the file name without extension) and the file path. pytest writes `classname` as the module path
from its root directory, so run pytest and `catalog push` from the repository root.

- A file holds one case (one `evidgate.id`), so a file with several tests cannot have all of them
  mapped by name today.
- A parametrized test does not map by its function name: pytest names each instance `test_x[1]`.
- Only a unique match counts. A testcase that matches nothing records no result: it is never counted
  as a pass, and its failure may not reach the gate, so keep the job failing on pytest's exit status.
- A planned member without a result leaves the run incomplete: the decision is never PASS.

## Run it

Run as one `sh` script from the repository root. `APP_DIGEST` is the digest of the build the tests
run against; replace the first two lines with your own build.

```sh
set -eu
test -f dist/app.whl
APP_DIGEST="sha256:$(sha256sum dist/app.whl | cut -d' ' -f1)"
COMMIT=$(git rev-parse HEAD)

evidgate auth login

evidgate catalog push --commit "$COMMIT" --json > push.json
SUITE_REVISION_ID=$(jq -r '.suites[] | select(.slug == "payments") | .suite_revision_id' push.json)

rm -f evidgate-manifest.json # the build never overwrites a file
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

# Set before the upload: it creates the producer spool that `runs finalize` reads.
export EVIDGATE_SPOOL_DIR="$PWD/.evidgate-spool"

# One execution key holds one report file: file number i of the shard gets key number i.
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

`gate` exits 0 for PASS, 1 for FAIL, 2 for INCONCLUSIVE or no decision yet, and 3 on an error. The
server reads the report in the background after the upload; if you get exit 2 right after finalizing,
run `gate` again.

The uploaded file must be under `./test-results` (or `./playwright-report`, or a directory named with
`--dir`).

## Reports and environments

- An execution key from `report_keys` only says which shard and report file an upload belongs to.
  Results are matched by their own test's `evidgate.id`.
- One execution key is for one report file. Two different files must never share a key: a later
  readable report with the same key and attempt replaces an earlier unreadable one, which would hide
  it. Only a corrected re-upload of the same file reuses its key.
- The script gives the files their keys in file name order, one each, and stops before uploading
  anything when the shard has more report files than planned tests. For more reports, write each
  pytest invocation to its own `test-results/<name>.xml`.
- Use one target environment (the default `default`): with more than one, no testcase name maps.
- Running the script again for the same commit and build gets the first run back, because
  `runs create` derives its Idempotency-Key from them. For a new run of the same build, pass
  `--idempotency-key <your CI job id>` to `runs create`.
