// The one comparison of script files with their list, used by `scripts verify`,
// `runs create --scripts` and `run`. Messages name a file only relative to its directory.
import { readdir, stat } from 'node:fs/promises';
import { basename, dirname, join, relative } from 'node:path';

import type { ScriptRevisionPin } from '@evidgate/sdk';
import { contentHashOf } from '@evidgate/healing-validator/script-text';

import { readFileBounded } from '../boundedFile.js';
import { CliError, escapeControlCharacters } from '../errors.js';
import { markerIds, readHead, scriptMarkerLines } from '../run/scriptMarkers.js';
import {
  maxListedScripts,
  maxScriptBytes,
  readScriptList,
  scriptFileName,
  scriptListName,
  type ListedScript,
} from './scriptList.js';

const scriptExtension = /\.[cm]?[jt]sx?$/;
const lineEndingHint =
  "line ending conversion by Git is the usual cause: add '*.spec.ts text eol=lf' to .gitattributes in the script directory";

export type ScriptProblemCode =
  'script_changed' | 'script_line_endings' | 'script_missing' | 'script_unlisted';

export interface ScriptProblem {
  readonly code: ScriptProblemCode;
  readonly file: string;
}

const hints: Readonly<Record<ScriptProblemCode, string>> = {
  script_changed: 'restore the file, or run evidgate scripts pull --force',
  script_line_endings: lineEndingHint,
  script_missing: 'run evidgate scripts pull to restore the listed files',
  script_unlisted:
    'move a draft elsewhere or pull the approved script; delete the file of a script that is no longer approved',
};

const messages: Readonly<Record<ScriptProblemCode, string>> = {
  script_changed: 'is not the approved text',
  script_line_endings: 'differs from the approved text in its line endings only',
  script_missing: 'is listed but cannot be found',
  script_unlisted: `carries a script marker but ${scriptListName} does not list it`,
};

/** The first problem names the error code; every problem gets its own detail line. */
function refuse(problems: readonly ScriptProblem[]): never {
  const [first] = problems;
  if (first === undefined) throw new Error('refuse needs a problem');
  throw new CliError(`${first.file} ${messages[first.code]}`, {
    code: first.code,
    hint: hints[first.code],
    details: problems.map((problem) => `${problem.code} file=${problem.file}`),
  });
}

/** How `bytes` differ from the approved hash, or `undefined` when they do not. */
function compare(bytes: Uint8Array, approved: string): ScriptProblemCode | undefined {
  if (contentHashOf(bytes) === approved) return undefined;
  const unix = Buffer.from(bytes).toString('utf8').replaceAll('\r\n', '\n');
  return contentHashOf(unix) === approved ? 'script_line_endings' : 'script_changed';
}

async function checkListed(path: string, approved: string): Promise<ScriptProblemCode | undefined> {
  const read = await readFileBounded(path, maxScriptBytes);
  if (read.ok) return compare(read.bytes, approved);
  return read.failure.kind === 'unreadable' && read.failure.errno === 'ENOENT'
    ? 'script_missing'
    : 'script_changed';
}

/** A raw file system error would print the absolute path, so only `what` is named. */
function unreadable(what: string): never {
  throw new CliError(`${what} cannot be read`, {
    code: 'script_unreadable',
    hint: 'check the permissions of the script directory and its files',
  });
}

/** The script files of `directory` that carry a marker and are not in `listed`, sorted. */
async function unlistedFiles(directory: string, listed: ReadonlySet<string>): Promise<string[]> {
  const entries = await readdir(directory).catch(() => unreadable('the script directory'));
  const names = entries.filter((name) => scriptExtension.test(name) && !listed.has(name)).sort();
  const found: string[] = [];
  for (const name of names) {
    const path = join(directory, name);
    const stats = await stat(path).catch(() => undefined);
    if (stats?.isFile() !== true) continue;
    const head = await readHead(path).catch(() => unreadable(escapeControlCharacters(name)));
    if (markerIds(head, scriptMarkerLines).length > 0) found.push(name);
  }
  return found;
}

/**
 * Compares every listed file of `directory` with its hash and looks for marker files the list
 * does not name. Returns the list, or refuses with every problem found.
 */
export async function checkScriptsDir(directory: string): Promise<readonly ListedScript[]> {
  const list = await readScriptList(directory);
  if (list === undefined) {
    throw new CliError(`the directory has no ${scriptListName}`, {
      code: 'script_list_invalid',
      hint: 'run evidgate scripts pull --out <dir> first',
    });
  }
  const problems: ScriptProblem[] = [];
  for (const script of list.scripts) {
    const file = scriptFileName(script.scriptId);
    const code = await checkListed(join(directory, file), script.contentHash);
    if (code !== undefined) problems.push({ code, file });
  }
  const names = new Set(list.scripts.map((script) => scriptFileName(script.scriptId)));
  for (const file of await unlistedFiles(directory, names)) {
    problems.push({ code: 'script_unlisted', file });
  }
  if (problems.length > 0) refuse(problems);
  return list.scripts;
}

/** The wire form of listed scripts, in script id order. */
export function toPins(scripts: readonly ListedScript[]): ScriptRevisionPin[] {
  return [...scripts]
    .sort((left, right) => (left.scriptId < right.scriptId ? -1 : 1))
    .map((script) => ({ script_id: script.scriptId, content_hash: script.contentHash }));
}

export interface SelectedScripts {
  /** The pins of the listed, unchanged files, in script id order. */
  readonly pins: readonly ScriptRevisionPin[];
  /** Files with a marker that no list names, relative to the root directory. */
  readonly unapproved: readonly string[];
}

/**
 * Judges each selected spec file against the list beside it, by file name and by marker id, so
 * neither a renamed nor an edited approved script runs as something else.
 */
export async function pinSelectedScripts(
  files: readonly string[],
  rootDir: string,
): Promise<SelectedScripts> {
  const lists = new Map<string, readonly ListedScript[]>();
  const pinned = new Map<string, ListedScript>();
  const unapproved: string[] = [];
  for (const path of files) {
    const directory = dirname(path);
    let listed = lists.get(directory);
    if (listed === undefined) {
      listed = (await readScriptList(directory))?.scripts ?? [];
      lists.set(directory, listed);
    }
    const file = basename(path);
    const read = await readFileBounded(path, maxScriptBytes);
    const ids = read.ok
      ? markerIds(Buffer.from(read.bytes).toString('utf8'), scriptMarkerLines)
      : [];
    const entries = listed.filter(
      (script) => scriptFileName(script.scriptId) === file || ids.includes(script.scriptId),
    );
    for (const entry of entries) {
      const code = read.ok ? compare(read.bytes, entry.contentHash) : 'script_changed';
      if (code !== undefined) refuse([{ code, file }]);
      // Two directories that list one script differently cannot both be what ran.
      const earlier = pinned.get(entry.scriptId)?.contentHash;
      if (earlier !== undefined && earlier !== entry.contentHash) {
        refuse([{ code: 'script_changed', file }]);
      }
      pinned.set(entry.scriptId, entry);
    }
    if (entries.length === 0 && ids.length > 0) unapproved.push(relative(rootDir, path));
  }
  if (pinned.size > maxListedScripts) {
    throw new CliError(`more than ${maxListedScripts} approved scripts are selected`, {
      code: 'script_limit',
      hint: 'narrow the selection with --script or --grep',
    });
  }
  return { pins: toPins([...pinned.values()]), unapproved };
}
