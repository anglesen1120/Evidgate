// `evidgate quickstart` — renders a CI recipe for this project to stdout or to a file. It is
// a pure local template: no network call, no token read, no cache read (`requireToken:
// false`). The GitHub template reads the project ingest token from the environment secret
// `EVIDGATE_INGEST_TOKEN` of the `evidgate-upload` environment, only in the upload job; the
// other settings are the repository variables `EVIDGATE_API_URL` and `EVIDGATE_EXECUTION`
// (a non-secret digest).
//
// The rendered CLI pin is the exact `version` from `packages/cli/package.json`
// (`readCliVersion`), never a range or `latest`, so a generated workflow keeps working after
// a release. The project value is interpolated into YAML and shell, so it is guarded by
// `renderableProject` first: a value that could break out of the template (a `${{ }}`
// expression, a quote, a colon, a leading dash) is refused as `invalid_config` and never
// echoed.
import { lstatSync } from 'node:fs';
import { mkdir, open, realpath, unlink } from 'node:fs/promises';
import { dirname, isAbsolute, join, relative, resolve, sep } from 'node:path';

import { CliError, escapeControlCharacters } from '../errors.js';
import { ExitCode } from '../exitCodes.js';
import { readCliVersion } from '../version.js';

import type { FileHandle } from 'node:fs/promises';
import type { CommandDefinition } from './index.js';

/** The two templates `--format` selects; `github` is the default. */
export type QuickstartFormat = 'github' | 'generic';

export interface QuickstartRender {
  readonly format: QuickstartFormat;
  readonly project: string;
  readonly version: string;
}

/**
 * The usage-error hint `main.ts` attaches to its parse-level usage errors (`helpHint`
 * there, module-private). Repeated here so the command-level usage errors carry the
 * same pointer (contracts/cli.md §5 `usage` row); keep the two literals in sync.
 */
const helpHint = "run 'evidgate --help' for usage";

/**
 * A project value safe to interpolate into a YAML scalar and a shell single-quoted string: an
 * alphanumeric first character, then alphanumerics, `.`, `_` and `-`, up to 128 characters.
 * This refuses `${{ … }}`, quotes, colons, whitespace and a leading `-`, so the rendered
 * template cannot be broken out of.
 */
const renderableProject = /^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$/;

/** The pinned action SHAs, kept identical to `.github/workflows/ci.yml` so a generated
 * workflow and this repository's own run the same action code. */
const checkoutAction = 'actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1';
const setupNodeAction = 'actions/setup-node@8fccf151e3ba8038c300f83b40c8fd1e94f9c5ce # v7.2.0';

export const quickstartCommand: CommandDefinition = {
  name: 'quickstart',
  summary: 'print a CI recipe for this project',
  requireToken: false,
  options: { format: { type: 'string' }, write: { type: 'string' } },
  // Runs before `main`'s `--verbose` dump, so an unrenderable project is refused without
  // that dump echoing the value into a CI log.
  validateConfig: (config) => {
    readProject(config.project);
  },
  run: async ({ config, io, values }) => {
    const format = readFormat(values.format);
    const project = readProject(config.project);
    const text = renderQuickstart({ format, project, version: readCliVersion() });
    const write = values.write;
    if (write === undefined) {
      io.stdout(text);
      return ExitCode.Ok;
    }
    if (typeof write !== 'string' || write.length === 0) {
      throw usageError('missing required flag --write');
    }
    const written = await writeTemplate(write, text);
    // S-2: the path is echoed back, so escape control/format characters (§5) — a
    // filename can carry them, and they must not forge a log line.
    io.stdout(`wrote ${escapeControlCharacters(written)}\n`);
    return ExitCode.Ok;
  },
};

/**
 * Renders the recipe for `format`, pinned to `version` and scoped to `project`. Pure:
 * the only input is the argument object, so a spec can compare the output byte-for-byte
 * with the committed `docs/quickstart/` examples.
 */
export function renderQuickstart({ format, project, version }: QuickstartRender): string {
  return format === 'generic' ? renderGeneric(project, version) : renderGithub(project, version);
}

/** `--format` defaults to `github`; any other value is a usage error. */
function readFormat(value: unknown): QuickstartFormat {
  if (value === undefined) {
    return 'github';
  }
  if (value === 'github' || value === 'generic') {
    return value;
  }
  throw usageError('--format must be github or generic');
}

/** Refuses a project the template cannot render; the value is never echoed back. */
function readProject(project: string): string {
  if (!renderableProject.test(project)) {
    throw new CliError(
      'invalid configuration: EVIDGATE_PROJECT (or --project): not renderable in a CI template',
      { code: 'invalid_config' },
    );
  }
  return project;
}

function usageError(message: string): CliError {
  return new CliError(message, { code: 'usage', hint: helpHint });
}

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
function renderGithub(project: string, version: string): string {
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

  upload:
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
    steps:
      - uses: ${checkoutAction}
        with:
          persist-credentials: false
      - uses: ${setupNodeAction}
        with:
          node-version: "22"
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
      # Create the run for that manifest and keep its id for the steps below. The ids
      # travel in the step env, never interpolated into the script. GITHUB_REF is a full
      # ref for this job's events (refs/heads/main); the CLI also accepts
      # refs/tags/<tag> and refs/pull/<n>/merge, and --json is what makes run_id
      # machine-readable.
      - id: run
        env:
          MANIFEST_ID: \${{ steps.manifest.outputs.manifest_id }}
          MANIFEST_HASH: \${{ steps.manifest.outputs.manifest_hash }}
        run: |
          out=$(${npx(version, 'runs create --manifest-id "$MANIFEST_ID" --manifest-hash "$MANIFEST_HASH" --ci-ref "$GITHUB_REF" --json')})
          run_id=$(printf '%s' "$out" | jq -r .run_id)
          echo "::add-mask::$run_id"
          echo "run_id=$run_id" >> "$GITHUB_OUTPUT"
      # The reporter writes one envelope per result into this job's spool directory; both
      # steps below read that same EVIDGATE_SPOOL_DIR. The reporter ships with the
      # Playwright adapter (04.3.1-T1, 04.3.3-T1), so run your suite through it here.
      # Send every spooled envelope for the run: batches of at most 500 events / 1 MiB,
      # each with an Idempotency-Key, retried inside EVIDGATE_SEND_DEADLINE. The spool is
      # never deleted by this step.
      - env:
          RUN_ID: \${{ steps.run.outputs.run_id }}
          EVIDGATE_SPOOL_DIR: \${{ github.workspace }}/.evidgate-spool
        run: ${npx(version, 'events send --run "$RUN_ID"')}
      # Declare this producer done: last_sequence and count come from the spool's ack
      # cursor. A 403 producer_slot_taken or 422 unknown_producer exits 3 with the server
      # code; the command is idempotent, so re-running it is safe. A sharded matrix runs
      # one producer per shard (shard-<index>) with that shard's --producer/--shard.
      - env:
          RUN_ID: \${{ steps.run.outputs.run_id }}
          MANIFEST_HASH: \${{ steps.manifest.outputs.manifest_hash }}
          EVIDGATE_SPOOL_DIR: \${{ github.workspace }}/.evidgate-spool
        run: ${npx(version, 'runs finalize --run "$RUN_ID" --producer shard-1 --shard 1 --manifest-hash "$MANIFEST_HASH"')}
      # Upload the evidence files this job produced (a trace, a video, the report). Each
      # file must sit under ./test-results or ./playwright-report (or a --dir root), and
      # its media type must be one the kind's policy accepts (an unknown extension needs
      # --media-type). --execution-key is the planned execution this shard ran: the
      # manifest's executions[] entry, stored as the repository VARIABLE
      # EVIDGATE_EXECUTION (a 64-hex digest, not a secret). The command hashes the
      # file, PUTs it to the presigned URL and verifies size and checksum at complete; a
      # 413 means the project's cap refused it.
      - env:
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
function renderGeneric(project: string, version: string): string {
  return `#!/bin/sh
# Evidgate quickstart — generic CI recipe (rendered by \`evidgate quickstart\`).
#
# Set EVIDGATE_API_URL in your CI's non-secret variables. Nothing else is stored:
# the CLI authenticates with a short-lived credential the CI injects.
#
# Credential, by name only — never put a value in this file:
#   EVIDGATE_INGEST_TOKEN  a project-scoped, revocable, rotatable ingest token
#                          created with an expiry (02.4.2), injected by the CI's
#                          masked secret store. Never committed, never echoed.
set -eu

: "\${EVIDGATE_API_URL:?EVIDGATE_API_URL must be set in the CI variables}"
export EVIDGATE_API_URL
export EVIDGATE_PROJECT='${project}'

# Exchange the credential for a short-lived Evidgate CI token. The token is written
# only to the 0600 cache, never printed.
${npx(version, 'auth login')}

# Optional: register this checkout's tests and suites. The ingest token needs the opt-in
# case:write scope, plus suite:write when the repository has an evidgate.suites.yaml. Push
# commits in order; set CI_COMMIT_SHA or pass --commit, and add --dry-run to list what is sent.
# ${npx(version, 'catalog push')}

# Generate evidgate-manifest.json beforehand with 'evidgate manifests build' (token needs
# suite:plan_read; see contracts/cli.md section 14). Then upload it and keep its ids in
# shell variables for the run step.
out=$(${npx(version, 'manifests upload --file evidgate-manifest.json --json')})
manifest_id=$(node -p 'JSON.parse(process.argv[1]).manifest_id' "$out")
manifest_hash=$(node -p 'JSON.parse(process.argv[1]).manifest_hash' "$out")

# Create the run for that manifest and keep its id for the steps below. Add --ci-ref
# refs/heads/<branch> (or refs/tags/<tag>) here to record where the run came from.
out=$(${npx(version, 'runs create --manifest-id "$manifest_id" --manifest-hash "$manifest_hash" --json')})
run_id=$(node -p 'JSON.parse(process.argv[1]).run_id' "$out")

# The reporter writes one envelope per result into this directory, and the two commands
# below read it. The reporter ships with the Playwright adapter (04.3.1-T1, 04.3.3-T1):
# run your suite through it before this point. Any absolute path works.
EVIDGATE_SPOOL_DIR="\${EVIDGATE_SPOOL_DIR:-$PWD/.evidgate-spool}"
export EVIDGATE_SPOOL_DIR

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
# --media-type. --execution-key is the planned execution this shard ran (the manifest's
# executions[] entry), a 64-hex digest the CI provides. The command hashes the file, PUTs
# it to the presigned URL and verifies size and checksum at complete, so a re-run never
# creates a second artifact row for the bytes.
: "\${EVIDGATE_EXECUTION:?set EVIDGATE_EXECUTION to the planned execution this shard ran}"
${npx(version, 'artifacts upload --run "$run_id" --file test-results/trace.zip --kind trace --execution-key "$EVIDGATE_EXECUTION"')}
`;
}

/**
 * Injectable fs seam for `writeTemplate`: a spec replaces `writeFile` to exercise the
 * post-`open` cleanup path without a real disk-full or I/O failure.
 */
export interface WriteTemplateDeps {
  /** Replaces `handle.writeFile`; the default writes `text` as UTF-8. */
  readonly writeFile?: (handle: FileHandle, text: string) => Promise<void>;
}

/**
 * Writes `text` to `target`, which must resolve inside the current working directory.
 * The escape check resolves symlinks on both sides — `realpath(cwd)` and the realpath of
 * the nearest existing parent of the target — so a `..` escape and a symlinked parent
 * that points outside are both refused. Comparing the raw `resolve` output against `cwd`
 * would wrongly reject a path that reaches the cwd through a symlink alias (macOS
 * `/tmp` → `/private/tmp`), so only the realpath comparison decides. The file is created
 * with the exclusive `wx` flag (never overwriting) and mode 0o644, and missing parent
 * directories inside the cwd are created. Returns the path relative to the cwd.
 *
 * Every filesystem failure is mapped to a `CliError`: a path-shape errno is `usage`, anything
 * else is `write_failed`, and the message is fixed — it never carries the Node error text or
 * an absolute path, which may be host-specific.
 */
export async function writeTemplate(
  target: string,
  text: string,
  deps: WriteTemplateDeps = {},
): Promise<string> {
  const cwd = process.cwd();
  const resolved = resolve(cwd, target);
  const existing = nearestExisting(dirname(resolved));
  let handle: FileHandle | undefined;
  let realTarget = '';
  try {
    const realCwd = await realpath(cwd);
    const realExisting = await realpath(existing);
    if (!isInside(realCwd, realExisting)) {
      throw usageError('--write must be inside the current working directory');
    }
    // The real path of the target: the existing ancestor resolved through symlinks plus
    // the not-yet-created tail, so `wrote <path>` is correct even through an alias.
    realTarget = join(realExisting, relative(existing, resolved));
    await mkdir(dirname(realTarget), { recursive: true });
    handle = await open(realTarget, 'wx', 0o644);
    const write =
      deps.writeFile ?? ((file: FileHandle, body: string) => file.writeFile(body, 'utf8'));
    await write(handle, text);
    await handle.close();
    handle = undefined;
    // S-1: re-check containment after creation. A local actor with write access inside
    // the cwd could have swapped a parent for a symlink between the check above and the
    // create; if the created file now resolves outside, remove it and refuse.
    const realCreated = await realpath(realTarget).catch(() => undefined);
    if (realCreated === undefined || !isInside(realCwd, realCreated)) {
      await unlink(realCreated ?? realTarget).catch(() => undefined);
      throw usageError('--write path escapes the working directory');
    }
    return relative(realCwd, realTarget);
  } catch (error) {
    if (error instanceof CliError) {
      throw error;
    }
    if (handle !== undefined) {
      // A failed write must not leave the created file behind, or a retry would hit
      // `file exists` on the exclusive create.
      await cleanupFailedWrite(handle, realTarget);
    }
    throw writeError(error);
  }
}

/**
 * True when `candidate` is `base` itself or sits under it, decided with `path.relative`
 * so the check is correct when `base` is the filesystem root (S-1): the old
 * `startsWith(base + sep)` test compared against `//` for `/` and wrongly rejected every
 * path. Exported for the pure unit test.
 */
export function isInside(base: string, candidate: string): boolean {
  const rel = relative(base, candidate);
  return rel === '' || (rel !== '..' && !rel.startsWith(`..${sep}`) && !isAbsolute(rel));
}

/**
 * Maps a filesystem failure in the `--write` path to a `CliError`. Path-shape errno codes are
 * `usage`; every other failure — permissions, read-only filesystem, full disk, I/O — is
 * `write_failed`. Each message is fixed and never contains the Node error message or an
 * absolute path.
 */
function writeError(error: unknown): CliError {
  switch ((error as NodeJS.ErrnoException | null)?.code) {
    case 'ENOENT':
      return usageError('cannot write --write path: no such directory');
    case 'ENOTDIR':
      return usageError('cannot write --write path: not a directory');
    case 'EISDIR':
      return usageError('cannot write --write path: is a directory');
    case 'EEXIST':
      return usageError('file exists');
    default:
      return new CliError('cannot write --write path', { code: 'write_failed' });
  }
}

/** Closes the handle and best-effort removes the file a failed write created. */
async function cleanupFailedWrite(handle: FileHandle, path: string): Promise<void> {
  await handle.close().catch(() => undefined);
  await unlink(path).catch(() => undefined);
}

/**
 * The nearest ancestor of `path` (including `path` itself) that exists, using `lstat`
 * so a symlink counts as existing even when its target does not. `realpath` of this
 * ancestor is what the escape check resolves.
 */
function nearestExisting(path: string): string {
  let current = path;
  for (;;) {
    try {
      lstatSync(current);
      return current;
    } catch {
      const parent = dirname(current);
      if (parent === current) {
        return current;
      }
      current = parent;
    }
  }
}
