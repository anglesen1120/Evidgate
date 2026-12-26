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
import { renderGeneric, renderGithub } from './quickstartTemplates.js';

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
