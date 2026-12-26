#!/bin/sh
# Evidgate quickstart — generic CI recipe (rendered by `evidgate quickstart`).
#
# Set EVIDGATE_API_URL in your CI's non-secret variables. Nothing else is stored:
# the CLI authenticates with a short-lived credential the CI injects.
#
# Credential, by name only — never put a value in this file:
#   EVIDGATE_INGEST_TOKEN  a project-scoped, revocable, rotatable ingest token
#                          created with an expiry, injected by the CI's masked
#                          secret store. Never committed, never echoed.
set -eu

: "${EVIDGATE_API_URL:?EVIDGATE_API_URL must be set in the CI variables}"
export EVIDGATE_API_URL
export EVIDGATE_PROJECT='my-project'

# REPLACE WITH YOUR BUILD. Build the artifact the tests run against before this script and
# export the content digest of what it produced as APP_DIGEST (sha256:<64 hex>); `runs
# create` records it as the component "app". The script refuses to run without it, so a
# run is never recorded against a build nobody named.
: "${APP_DIGEST:?set APP_DIGEST to the sha256 digest of the build the tests run against}"

# Exchange the credential for a short-lived Evidgate CI token. The token is written
# only to the 0600 cache, never printed.
npx --yes --package @evidgate/cli@0.0.0 -- evidgate auth login

# Optional: register this checkout's tests and suites. The ingest token needs the opt-in
# case:write scope, plus suite:write when the repository has an evidgate.suites.yaml. Push
# commits in order; set CI_COMMIT_SHA or pass --commit, and add --dry-run to list what is sent.
# npx --yes --package @evidgate/cli@0.0.0 -- evidgate catalog push

# Build evidgate-manifest.json before the upload (the token needs suite:plan_read; see
# contracts/cli.md section 14):
# npx --yes --package @evidgate/cli@0.0.0 -- evidgate manifests build --suite-revision <uuid> --playwright-list playwright-list.json --target-env default --environment-revision-id <uuid> --out evidgate-manifest.json
# Always pass --environment-revision-id: a manifest without it makes `runs create` fail with
# unknown_environment_revision. An administrator creates the environment revision
# (POST /v1/projects/{p}/environments/{e}/revisions, permission environment:write, which an
# ingest token does not have) and gives you its id. A suite that reports through a file
# (pytest --junitxml) builds with --all-members --producer-kind pytest-junitxml instead of
# --playwright-list. Then upload the manifest and keep its ids in shell variables.
out=$(npx --yes --package @evidgate/cli@0.0.0 -- evidgate manifests upload --file evidgate-manifest.json --json)
manifest_id=$(node -p 'JSON.parse(process.argv[1]).manifest_id' "$out")
manifest_hash=$(node -p 'JSON.parse(process.argv[1]).manifest_hash' "$out")

# Create the run for that manifest and keep its id for the steps below. --commit is the
# commit whose files the build was made from: the checked-out HEAD here; pass the commit
# your CI built from if it differs. Add --ci-ref refs/heads/<branch> (or refs/tags/<tag>)
# to record where the run came from. --origin ci records that CI made the run: without it
# the run never counts for script stability. A job that runs approved generated scripts
# (`evidgate scripts pull`) also passes --scripts <dir>. The Idempotency-Key is derived from
# these values, so a second job on the same manifest, commit and build gets the first run back:
# pass --idempotency-key <job id> when it must be a run of its own.
commit=$(git rev-parse HEAD)
out=$(npx --yes --package @evidgate/cli@0.0.0 -- evidgate runs create --manifest-id "$manifest_id" --manifest-hash "$manifest_hash" --commit "$commit" --component app="$APP_DIGEST" --origin ci --json)
run_id=$(node -p 'JSON.parse(process.argv[1]).run_id' "$out")

# The reporter writes one envelope per result into this directory, and the commands below
# read it. Any absolute path works.
EVIDGATE_SPOOL_DIR="${EVIDGATE_SPOOL_DIR:-$PWD/.evidgate-spool}"
export EVIDGATE_SPOOL_DIR

# REPLACE `npm test` with your test command, with @evidgate/playwright-reporter listed in your
# Playwright config. The reporter reads EVIDGATE_RUN_ID and EVIDGATE_SPOOL_DIR.
# EVIDGATE_TARGET_ENV=default is the target environment of the manifest (--target-env defaults
# to default): without it the reporter uses the Playwright project name, and none, or a name
# such as chromium, matches no planned execution. A failing suite must not stop the script
# before its results are sent, so its status is kept for the end.
test_status=0
EVIDGATE_RUN_ID="$run_id" EVIDGATE_TARGET_ENV=default npm test || test_status=$?

# Send every spooled envelope for the run: batches of at most 500 events / 1 MiB, each
# with an Idempotency-Key, retried inside EVIDGATE_SEND_DEADLINE. It never deletes the
# spool, so a re-run after a failure resumes from the first unacked sequence.
npx --yes --package @evidgate/cli@0.0.0 -- evidgate events send --run "$run_id"

# Declare this producer done: last_sequence and count come from the spool's ack cursor.
# A 403 producer_slot_taken or 422 unknown_producer exits 3 with the server code; the
# command is idempotent, so re-running it is safe. One producer per shard: shard-<index>
# with --shard its 1-based manifest index.
npx --yes --package @evidgate/cli@0.0.0 -- evidgate runs finalize --run "$run_id" --producer shard-1 --shard 1 --manifest-hash "$manifest_hash"

# Upload the evidence files this run produced. Each file must sit under ./test-results or
# ./playwright-report (or a --dir root); an extension the kind's policy does not name needs
# --media-type. --execution-key is the key of one planned test (64 hex, the
# same in every run; `manifests build --all-members --json` prints them as report_keys), which
# the CI provides. The command hashes the file, PUTs
# it to the presigned URL and verifies size and checksum at complete, so a re-run never
# creates a second artifact row for the bytes.
: "${EVIDGATE_EXECUTION:?set EVIDGATE_EXECUTION to the planned execution this shard ran}"
npx --yes --package @evidgate/cli@0.0.0 -- evidgate artifacts upload --run "$run_id" --file test-results/trace.zip --kind trace --execution-key "$EVIDGATE_EXECUTION"

# The pipeline fails when the suite failed.
exit "$test_status"
