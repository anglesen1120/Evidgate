// Decides what a `scripts pull` writes before the first byte is written: every downloaded
// script is compared with the file at its name and the existing list, so one local change
// refuses the whole pull instead of half-replacing the directory.
import { lstat } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { contentHashOf } from '@evidgate/healing-validator/script-text';

import { readFileBounded } from '../boundedFile.js';
import { CliError } from '../errors.js';

import {
  maxListedScripts,
  maxScriptBytes,
  scriptFileName,
  serializeScriptList,
  type ListedScript,
  type ScriptList,
} from './scriptList.js';

import type { DownloadedScript } from './scriptDownload.js';

/**
 * Refuses an `--out` that is not a real directory. `resolve` strips a trailing separator, so
 * a symlink named with one is still seen as the symlink it is.
 */
export async function assertOutDirectory(outDir: string): Promise<string> {
  const path = resolve(outDir);
  const stats = await lstat(path).catch(() => undefined);
  if (stats === undefined) {
    throw new CliError('--out must be an existing directory', { code: 'write_failed' });
  }
  if (stats.isSymbolicLink()) {
    throw new CliError('--out must be a real directory, not a symlink', { code: 'write_failed' });
  }
  if (!stats.isDirectory()) {
    throw new CliError('--out must be an existing directory', { code: 'write_failed' });
  }
  return path;
}

type FileDecision = 'write' | 'unchanged';

/** What the file at the script's name holds, decided without following a symlink. */
async function decideFile(
  directory: string,
  script: DownloadedScript,
  oldHash: string | undefined,
  force: boolean,
): Promise<FileDecision | 'conflict'> {
  const path = join(directory, scriptFileName(script.scriptId));
  const stats = await lstat(path).catch(() => undefined);
  if (stats === undefined) return 'write';
  if (!force && (stats.isSymbolicLink() || !stats.isFile())) return 'conflict';
  const read = await readFileBounded(path, maxScriptBytes, { noFollow: true });
  if (!read.ok) return force ? 'write' : 'conflict';
  const bytes = Buffer.from(read.bytes);
  if (bytes.equals(Buffer.from(script.content, 'utf8'))) return 'unchanged';
  if (oldHash !== undefined && contentHashOf(bytes) === oldHash) return 'write';
  return force ? 'write' : 'conflict';
}

export interface PullPlan {
  /** Scripts whose files must be written or replaced, in downloaded order. */
  readonly writes: readonly DownloadedScript[];
  readonly unchanged: number;
  /** Files of dropped list entries, relative to the directory; their files are kept. */
  readonly noLongerApproved: readonly string[];
  /** The new list text, or `undefined` when the list file already holds exactly it. */
  readonly listText: string | undefined;
}

function nextList(
  existing: readonly ListedScript[],
  downloaded: readonly DownloadedScript[],
  selected: boolean,
): { entries: ListedScript[]; noLongerApproved: string[] } {
  const fresh = downloaded.map((script) => ({
    scriptId: script.scriptId,
    contentHash: script.contentHash,
  }));
  if (!selected) {
    const ids = new Set(fresh.map((script) => script.scriptId));
    const dropped = existing.filter((script) => !ids.has(script.scriptId));
    return {
      entries: fresh,
      noLongerApproved: dropped.map((script) => scriptFileName(script.scriptId)),
    };
  }
  const byId = new Map(existing.map((script) => [script.scriptId, script]));
  for (const script of fresh) byId.set(script.scriptId, script);
  if (byId.size > maxListedScripts) {
    throw new CliError(`the list would hold ${byId.size} scripts, more than ${maxListedScripts}`, {
      code: 'script_limit',
      hint: 'pull a full directory without --script, or remove entries',
    });
  }
  return { entries: [...byId.values()], noLongerApproved: [] };
}

/**
 * Plans one pull. `selected` is true for a `--script` pull, which keeps the other entries
 * of the list; a full pull lists exactly the downloaded set.
 */
export async function planPull(
  directory: string,
  existing: ScriptList | undefined,
  downloaded: readonly DownloadedScript[],
  selected: boolean,
  force: boolean,
): Promise<PullPlan> {
  const old = new Map((existing?.scripts ?? []).map((script) => [script.scriptId, script]));
  const conflicts: string[] = [];
  const writes: DownloadedScript[] = [];
  let unchanged = 0;
  for (const script of downloaded) {
    const decision = await decideFile(
      directory,
      script,
      old.get(script.scriptId)?.contentHash,
      force,
    );
    if (decision === 'conflict') conflicts.push(scriptFileName(script.scriptId));
    else if (decision === 'unchanged') unchanged += 1;
    else writes.push(script);
  }
  if (conflicts.length > 0) {
    throw new CliError(`script files differ from the approved text: ${conflicts.join(', ')}`, {
      code: 'script_local_change',
      hint: 'move the changed files aside, or rerun with --force to replace them',
      details: conflicts.map((file) => `script_local_change file=${file}`),
    });
  }
  const { entries, noLongerApproved } = nextList(existing?.scripts ?? [], downloaded, selected);
  const text = serializeScriptList(entries);
  return {
    writes,
    unchanged,
    noLongerApproved,
    listText: existing?.text === text ? undefined : text,
  };
}
