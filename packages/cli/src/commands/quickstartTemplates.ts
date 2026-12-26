// The two CI recipes `evidgate quickstart` renders. Pure string builders: the only inputs are the
// project (already guarded by `renderableProject`) and the pinned CLI version, so a spec can
// compare the output byte-for-byte with the committed `docs/quickstart/` examples.

/** The pinned action SHAs, kept identical to `.github/workflows/ci.yml` so a generated
 * workflow and this repository's own run the same action code. */
const checkoutAction = 'actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1';
const setupNodeAction = 'actions/setup-node@8fccf151e3ba8038c300f83b40c8fd1e94f9c5ce # v7.2.0';

/** The pinned invocation of the published CLI, shared by both templates. */
function npx(version: string, args: string): string {
  return `npx --yes --package @evidgate/cli@${version} -- evidgate ${args}`;
}

/**
 * The GitHub Actions template. Fork-safe by construction (mirroring
 * `fixtures/ci-recipes/github-fork-safe.yml`): the workflow grants nothing at the top level;
 * the credential-free `test` job runs on `pull_request` and `push`; the `upload` job that
 * mints the token runs only on `workflow_dispatch` or a push to the default branch, inside the
 * environment `evidgate-upload`, with `contents: read` only. The ingest token is the one secret
 * (`secrets.EVIDGATE_INGEST_TOKEN`, an environment secret, read by the `auth login` step alone).
 * `EVIDGATE_API_URL` and `EVIDGATE_EXECUTION` are repository configuration VARIABLES
 * (`EVIDGATE_EXECUTION` is the planned execution's 64-hex digest, not a secret). The rules and
 * their sources are in `docs/security/customer-ci-recipe.md`.
 */
export function renderGithub(project: string, version: string): string {
  return [
    githubHeaderAndTestJob(),
    githubUploadJobHead(project),
    githubBuildAndManifestSteps(version),
    githubRunAndSuiteSteps(version),
    githubSendAndUploadSteps(version),
  ].join('');
}

function githubHeaderAndTestJob(): string {
  return `# Evidgate quickstart — GitHub Actions workflow (rendered by \`evidgate quickstart\`).
#
# The stored settings are repository configuration VARIABLES: EVIDGATE_API_URL and
# EVIDGATE_EXECUTION (Settings → Secrets and variables → Actions → Variables; the
# execution key is a 64-hex digest, not a secret). The one secret is the project ingest
# token: store it as the secret EVIDGATE_INGEST_TOKEN of the \`evidgate-upload\`
# environment (create it with an expiry), never as a repository secret.
#
# Fork-safe by construction: \`test\` runs on pull_request and holds no Evidgate setting
# and no token; \`upload\` mints the token only on a workflow_dispatch or push from the
# default branch. The rules and their sources: docs/security/customer-ci-recipe.md.
name: evidgate

on:
  push:
    branches:
      - main
  pull_request:
  workflow_dispatch:

# R3: nothing at workflow level; a job without its own permissions block gets nothing.
permissions: {}

jobs:
  test:
    if: "github.event_name != 'workflow_dispatch'"
    runs-on: ubuntu-24.04
    # R3: read the code, nothing else. A fork pull request gets a read-only token anyway.
    permissions:
      contents: read
    steps:
      - uses: ${checkoutAction}
        with:
          persist-credentials: false
      - uses: ${setupNodeAction}
        with:
          node-version: "22"
      # Replace with your build and test commands. This job holds no Evidgate setting
      # and no token, so a fork pull request runs it safely.
      - run: npm ci
      - run: npm test

`;
}

function githubUploadJobHead(project: string): string {
  return `  upload:
    needs:
      - test
    # Runs only on a maintainer's workflow_dispatch from the default branch (the test
    # job is skipped then) or after a green push to the default branch. Never for a
    # pull_request event.
    if: "\${{ !cancelled() && ((github.event_name == 'workflow_dispatch' && github.ref == 'refs/heads/main') || (github.event_name == 'push' && github.ref == 'refs/heads/main' && needs.test.result == 'success')) }}"
    runs-on: ubuntu-24.04
    # The environment holds only the ingest token secret: create it with required
    # reviewers and a deployment branch rule for \`main\` before first use — its rules
    # gate the job, so only a trusted run can read the token. Referencing an environment that
    # does not exist auto-creates it with no protection rules:
    # https://docs.github.com/en/actions/deployment/targeting-different-environments/using-environments-for-deployment
    environment: evidgate-upload
    # R3: read the code, nothing else; the Evidgate credential is not a GitHub permission.
    permissions:
      contents: read
    env:
      EVIDGATE_API_URL: \${{ vars.EVIDGATE_API_URL }}
      EVIDGATE_PROJECT: "${project}"
`;
}

/** Checkout, the build that states its digest, login and the manifest upload. */
function githubBuildAndManifestSteps(version: string): string {
  return `    steps:
      - uses: ${checkoutAction}
        with:
          persist-credentials: false
      - uses: ${setupNodeAction}
        with:
          node-version: "22"
      # REPLACE WITH YOUR BUILD. Build the artifact the tests run against and write the
      # content digest of what it produced to this step's output: \`runs create\` records it
      # as the component "app". The step runs before \`auth login\`, so the build never sees
      # the credential cache, and its guards make a missing or empty build fail instead of
      # hashing nothing (that digest is a constant and would look like a real build). The
      # digest is masked first because R4 in docs/security/customer-ci-recipe.md requires
      # a masked payload in $GITHUB_OUTPUT.
      - id: build
        run: |
          set -euo pipefail
          npm ci
          npm run build
          test -d dist
          test -n "$(find dist -type f -print -quit)"
          digest=$(find dist -type f -print0 | LC_ALL=C sort -z | xargs -0 sha256sum | sha256sum | cut -d' ' -f1)
          echo "::add-mask::$digest"
          echo "app_digest=sha256:$digest" >> "$GITHUB_OUTPUT"
      # Exchange the ingest token for a short-lived Evidgate CI token. The token is
      # written only to the 0600 cache, never printed. Only this step reads the secret;
      # the steps below use the cached token.
      - env:
          EVIDGATE_INGEST_TOKEN: \${{ secrets.EVIDGATE_INGEST_TOKEN }}
        run: ${npx(version, 'auth login')}
      # Optional: register this checkout's tests and suites. The ingest token needs the
      # opt-in case:write scope, plus suite:write when the repository has an
      # evidgate.suites.yaml. Push commits in order; add --dry-run to list what is sent.
      # - run: ${npx(version, 'catalog push')}
      # Build evidgate-manifest.json before the upload (the token needs suite:plan_read):
      # npx playwright test --list --reporter=json > playwright-list.json
      # - run: ${npx(version, 'manifests build --suite-revision <uuid> --playwright-list playwright-list.json --target-env default --environment-revision-id <uuid> --out evidgate-manifest.json')}
      # Always pass --environment-revision-id: a manifest without it makes \`runs create\`
      # fail with unknown_environment_revision. An administrator creates the environment
      # revision (POST /v1/projects/{p}/environments/{e}/revisions, permission
      # environment:write, which an ingest token does not have) and gives you its id. A
      # suite that reports through a file (pytest --junitxml) builds with --all-members
      # --producer-kind pytest-junitxml instead of --playwright-list.
      # Upload the manifest and keep its ids for the run step. Each id is registered
      # with ::add-mask:: before the $GITHUB_OUTPUT write: R4 in
      # docs/security/customer-ci-recipe.md requires a masked payload there (the
      # runner then redacts the ids in the log).
      - id: manifest
        run: |
          out=$(${npx(version, 'manifests upload --file evidgate-manifest.json --json')})
          manifest_id=$(printf '%s' "$out" | jq -r .manifest_id)
          manifest_hash=$(printf '%s' "$out" | jq -r .manifest_hash)
          echo "::add-mask::$manifest_id"
          echo "::add-mask::$manifest_hash"
          echo "manifest_id=$manifest_id" >> "$GITHUB_OUTPUT"
          echo "manifest_hash=$manifest_hash" >> "$GITHUB_OUTPUT"
`;
}

/** Run create with the build identity, then the suite that fills the spool. */
function githubRunAndSuiteSteps(version: string): string {
  return `      # Create the run for that manifest and keep its id for the steps below. The ids
      # travel in the step env, never interpolated into the script. GITHUB_REF is a full
      # ref for this job's events (refs/heads/main); the CLI also accepts
      # refs/tags/<tag> and refs/pull/<n>/merge, and --json is what makes run_id
      # machine-readable. --commit is the commit whose files the build was made from:
      # GITHUB_SHA is the checked-out commit for the push and workflow_dispatch events
      # this job runs on, but for a pull_request event it is the merge commit, so pass
      # the commit you checked out there. --component app=<digest> is the build step's
      # output; a release binds the run only when its components carry the same digests.
      # --origin ci records that CI made the run: without it the origin is unknown and the run
      # never counts for script stability. A job that runs approved generated scripts
      # (\`evidgate scripts pull\`) also passes --scripts <dir>. The Idempotency-Key is derived
      # from these values, so a second job on the same manifest, commit and build gets the first
      # run back: pass --idempotency-key <job id> when it must be a run of its own.
      - id: run
        env:
          MANIFEST_ID: \${{ steps.manifest.outputs.manifest_id }}
          MANIFEST_HASH: \${{ steps.manifest.outputs.manifest_hash }}
          APP_DIGEST: \${{ steps.build.outputs.app_digest }}
        run: |
          out=$(${npx(version, 'runs create --manifest-id "$MANIFEST_ID" --manifest-hash "$MANIFEST_HASH" --ci-ref "$GITHUB_REF" --commit "$GITHUB_SHA" --component app="$APP_DIGEST" --origin ci --json')})
          run_id=$(printf '%s' "$out" | jq -r .run_id)
          echo "::add-mask::$run_id"
          echo "run_id=$run_id" >> "$GITHUB_OUTPUT"
      # REPLACE \`npm test\` with your test command, with @evidgate/playwright-reporter listed in
      # your Playwright config. The reporter reads the run id and the spool directory from this
      # step's environment and writes one envelope per result there. EVIDGATE_TARGET_ENV=default
      # is the target environment of the manifest (--target-env defaults to default): without it
      # the reporter uses the Playwright project name, and none, or a name such as chromium,
      # matches no planned execution.
      - id: suite
        env:
          EVIDGATE_RUN_ID: \${{ steps.run.outputs.run_id }}
          EVIDGATE_SPOOL_DIR: \${{ github.workspace }}/.evidgate-spool
          EVIDGATE_TARGET_ENV: default
        run: npm test
`;
}

/** Spool send, finalize and the evidence upload; they run even when the suite failed. */
function githubSendAndUploadSteps(version: string): string {
  return `      # Send every spooled envelope for the run: batches of at most 500 events / 1 MiB,
      # each with an Idempotency-Key, retried inside EVIDGATE_SEND_DEADLINE. The spool is
      # never deleted by this step. The steps from here on run whenever the suite ran, also
      # after a failure, so failing results reach the run; the suite step still fails the job.
      - if: \${{ !cancelled() && steps.suite.outcome != 'skipped' }}
        env:
          RUN_ID: \${{ steps.run.outputs.run_id }}
          EVIDGATE_SPOOL_DIR: \${{ github.workspace }}/.evidgate-spool
        run: ${npx(version, 'events send --run "$RUN_ID"')}
      # Declare this producer done: last_sequence and count come from the spool's ack
      # cursor. A 403 producer_slot_taken or 422 unknown_producer exits 3 with the server
      # code; the command is idempotent, so re-running it is safe. A sharded matrix runs
      # one producer per shard (shard-<index>) with that shard's --producer/--shard.
      - if: \${{ !cancelled() && steps.suite.outcome != 'skipped' }}
        env:
          RUN_ID: \${{ steps.run.outputs.run_id }}
          MANIFEST_HASH: \${{ steps.manifest.outputs.manifest_hash }}
          EVIDGATE_SPOOL_DIR: \${{ github.workspace }}/.evidgate-spool
        run: ${npx(version, 'runs finalize --run "$RUN_ID" --producer shard-1 --shard 1 --manifest-hash "$MANIFEST_HASH"')}
      # Upload the evidence files this job produced (a trace, a video, the report). Each
      # file must sit under ./test-results or ./playwright-report (or a --dir root), and
      # its media type must be one the kind's policy accepts (an unknown extension needs
      # --media-type). --execution-key is the key of one planned test (64 hex,
      # not a secret, the same in every run; \`manifests build --all-members --json\` prints them
      # as report_keys), stored as the repository VARIABLE EVIDGATE_EXECUTION. The command hashes the
      # file, PUTs it to the presigned URL and verifies size and checksum at complete; a
      # 413 means the project's cap refused it.
      - if: \${{ !cancelled() && steps.suite.outcome != 'skipped' }}
        env:
          RUN_ID: \${{ steps.run.outputs.run_id }}
          EVIDGATE_EXECUTION: \${{ vars.EVIDGATE_EXECUTION }}
          EVIDGATE_SPOOL_DIR: \${{ github.workspace }}/.evidgate-spool
        run: |
          ${npx(version, 'artifacts upload --run "$RUN_ID" --file test-results/trace.zip --kind trace --execution-key "$EVIDGATE_EXECUTION"')}
          ${npx(version, 'artifacts upload --run "$RUN_ID" --file playwright-report/index.html --kind raw_report --media-type text/html --execution-key "$EVIDGATE_EXECUTION"')}
`;
}

/**
 * The generic template: a POSIX `sh` script, not YAML ([DECISION] V1 CI integration is
 * GitHub Actions; other CIs are per-project configuration, 00 §1 decision 2026-10-02).
 * `EVIDGATE_API_URL` comes from the CI's non-secret variables; the credential is named
 * only — `EVIDGATE_INGEST_TOKEN` — and injected by the CI.
 */
export function renderGeneric(project: string, version: string): string {
  return [genericSetup(project, version), genericRun(version), genericSendAndUpload(version)].join(
    '',
  );
}

function genericSetup(project: string, version: string): string {
  return `#!/bin/sh
# Evidgate quickstart — generic CI recipe (rendered by \`evidgate quickstart\`).
#
# Set EVIDGATE_API_URL in your CI's non-secret variables. Nothing else is stored:
# the CLI authenticates with a short-lived credential the CI injects.
#
# Credential, by name only — never put a value in this file:
#   EVIDGATE_INGEST_TOKEN  a project-scoped, revocable, rotatable ingest token
#                          created with an expiry, injected by the CI's masked
#                          secret store. Never committed, never echoed.
set -eu

: "\${EVIDGATE_API_URL:?EVIDGATE_API_URL must be set in the CI variables}"
export EVIDGATE_API_URL
export EVIDGATE_PROJECT='${project}'

# REPLACE WITH YOUR BUILD. Build the artifact the tests run against before this script and
# export the content digest of what it produced as APP_DIGEST (sha256:<64 hex>); \`runs
# create\` records it as the component "app". The script refuses to run without it, so a
# run is never recorded against a build nobody named.
: "\${APP_DIGEST:?set APP_DIGEST to the sha256 digest of the build the tests run against}"

# Exchange the credential for a short-lived Evidgate CI token. The token is written
# only to the 0600 cache, never printed.
${npx(version, 'auth login')}

# Optional: register this checkout's tests and suites. The ingest token needs the opt-in
# case:write scope, plus suite:write when the repository has an evidgate.suites.yaml. Push
# commits in order; set CI_COMMIT_SHA or pass --commit, and add --dry-run to list what is sent.
# ${npx(version, 'catalog push')}

# Build evidgate-manifest.json before the upload (the token needs suite:plan_read; see
# contracts/cli.md section 14):
# ${npx(version, 'manifests build --suite-revision <uuid> --playwright-list playwright-list.json --target-env default --environment-revision-id <uuid> --out evidgate-manifest.json')}
# Always pass --environment-revision-id: a manifest without it makes \`runs create\` fail with
# unknown_environment_revision. An administrator creates the environment revision
# (POST /v1/projects/{p}/environments/{e}/revisions, permission environment:write, which an
# ingest token does not have) and gives you its id. A suite that reports through a file
# (pytest --junitxml) builds with --all-members --producer-kind pytest-junitxml instead of
# --playwright-list. Then upload the manifest and keep its ids in shell variables.
out=$(${npx(version, 'manifests upload --file evidgate-manifest.json --json')})
manifest_id=$(node -p 'JSON.parse(process.argv[1]).manifest_id' "$out")
manifest_hash=$(node -p 'JSON.parse(process.argv[1]).manifest_hash' "$out")
`;
}

function genericRun(version: string): string {
  return `
# Create the run for that manifest and keep its id for the steps below. --commit is the
# commit whose files the build was made from: the checked-out HEAD here; pass the commit
# your CI built from if it differs. Add --ci-ref refs/heads/<branch> (or refs/tags/<tag>)
# to record where the run came from. --origin ci records that CI made the run: without it
# the run never counts for script stability. A job that runs approved generated scripts
# (\`evidgate scripts pull\`) also passes --scripts <dir>. The Idempotency-Key is derived from
# these values, so a second job on the same manifest, commit and build gets the first run back:
# pass --idempotency-key <job id> when it must be a run of its own.
commit=$(git rev-parse HEAD)
out=$(${npx(version, 'runs create --manifest-id "$manifest_id" --manifest-hash "$manifest_hash" --commit "$commit" --component app="$APP_DIGEST" --origin ci --json')})
run_id=$(node -p 'JSON.parse(process.argv[1]).run_id' "$out")

# The reporter writes one envelope per result into this directory, and the commands below
# read it. Any absolute path works.
EVIDGATE_SPOOL_DIR="\${EVIDGATE_SPOOL_DIR:-$PWD/.evidgate-spool}"
export EVIDGATE_SPOOL_DIR

# REPLACE \`npm test\` with your test command, with @evidgate/playwright-reporter listed in your
# Playwright config. The reporter reads EVIDGATE_RUN_ID and EVIDGATE_SPOOL_DIR.
# EVIDGATE_TARGET_ENV=default is the target environment of the manifest (--target-env defaults
# to default): without it the reporter uses the Playwright project name, and none, or a name
# such as chromium, matches no planned execution. A failing suite must not stop the script
# before its results are sent, so its status is kept for the end.
test_status=0
EVIDGATE_RUN_ID="$run_id" EVIDGATE_TARGET_ENV=default npm test || test_status=$?
`;
}

function genericSendAndUpload(version: string): string {
  return `
# Send every spooled envelope for the run: batches of at most 500 events / 1 MiB, each
# with an Idempotency-Key, retried inside EVIDGATE_SEND_DEADLINE. It never deletes the
# spool, so a re-run after a failure resumes from the first unacked sequence.
${npx(version, 'events send --run "$run_id"')}

# Declare this producer done: last_sequence and count come from the spool's ack cursor.
# A 403 producer_slot_taken or 422 unknown_producer exits 3 with the server code; the
# command is idempotent, so re-running it is safe. One producer per shard: shard-<index>
# with --shard its 1-based manifest index.
${npx(version, 'runs finalize --run "$run_id" --producer shard-1 --shard 1 --manifest-hash "$manifest_hash"')}

# Upload the evidence files this run produced. Each file must sit under ./test-results or
# ./playwright-report (or a --dir root); an extension the kind's policy does not name needs
# --media-type. --execution-key is the key of one planned test (64 hex, the
# same in every run; \`manifests build --all-members --json\` prints them as report_keys), which
# the CI provides. The command hashes the file, PUTs
# it to the presigned URL and verifies size and checksum at complete, so a re-run never
# creates a second artifact row for the bytes.
: "\${EVIDGATE_EXECUTION:?set EVIDGATE_EXECUTION to the planned execution this shard ran}"
${npx(version, 'artifacts upload --run "$run_id" --file test-results/trace.zip --kind trace --execution-key "$EVIDGATE_EXECUTION"')}

# The pipeline fails when the suite failed.
exit "$test_status"
`;
}
