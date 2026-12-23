// The unfinished local run of one spool and project. It is written before the create request,
// so whatever happens after it the same command replays that request and reaches the same run.
import { createHash } from 'node:crypto';
import { constants } from 'node:fs';
import { rm, type FileHandle } from 'node:fs/promises';
import { dirname, join, resolve } from 'node:path';

import { CliError } from '../errors.js';
import { hardenDirectory, mkdirOwned, openVerifiedFile } from '../spoolFs.js';
import { writePrivateFileAtomic } from '../writePrivateFile.js';

import type { RunArgs } from './runArgs.js';

const maxPointerBytes = 64 * 1024;
const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const hashPattern = /^sha256:[0-9a-f]{64}$/;
const keyPattern = /^[0-9a-f]{64}$/;

export interface RunPointer {
  readonly manifestId: string;
  readonly manifestHash: string;
  /** The create request's idempotency key, random per run. */
  readonly idempotencyKey: string;
  readonly selected: number;
  readonly planned: number;
  /** What the developer asked for; results are only resumed by the same request. */
  readonly selection: string;
  /** Absent until the create request is answered. */
  readonly runId?: string;
  /** Artifact kinds the run's capture configuration switched off. */
  readonly disabledKinds: readonly string[];
}

/** The directory holding the pointer and its lock; one per server and project. */
export function pointerDirectory(spoolDir: string, apiUrl: string, project: string): string {
  const scope = createHash('sha256')
    .update(JSON.stringify([apiUrl, project]))
    .digest('hex');
  return join(spoolDir, `local-run-${scope.slice(0, 32)}`);
}

export function selectionDigest(args: RunArgs, cwd: string): string {
  const asked = [
    args.suiteRevision,
    args.build,
    args.grep ?? null,
    [...args.scripts].sort(),
    args.playwrightProject ?? null,
    resolve(cwd, args.config ?? '.'),
  ];
  return createHash('sha256').update(JSON.stringify(asked)).digest('hex');
}

/** The pointer steers what is sent, so its directory must be a real one of this user. */
export async function preparePointerDirectory(directory: string): Promise<void> {
  try {
    await mkdirOwned(directory);
    await hardenDirectory(directory);
  } catch (error) {
    if (error instanceof CliError) throw error;
    const reason = error instanceof Error && 'code' in error ? String(error.code) : 'unknown';
    throw new CliError(`cannot use the spool directory '${dirname(directory)}' (${reason})`, {
      code: 'spool_unsafe_path',
    });
  }
}

function unreadable(directory: string): CliError {
  return new CliError('the record of the unfinished run cannot be used', {
    code: 'run_mismatch',
    hint: `delete '${join(directory, 'pointer.json')}' to start a new run`,
  });
}

function parsePointer(text: string): RunPointer | undefined {
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch {
    return undefined;
  }
  if (typeof value !== 'object' || value === null) return undefined;
  const record: Record<string, unknown> = { ...value };
  const { manifestId, manifestHash, idempotencyKey, selected, planned, runId } = record;
  const disabled: unknown = record['disabledKinds'];
  const selection: unknown = record['selection'];
  if (typeof selection !== 'string' || !keyPattern.test(selection)) return undefined;
  if (typeof manifestId !== 'string' || !uuidPattern.test(manifestId)) return undefined;
  if (typeof manifestHash !== 'string' || !hashPattern.test(manifestHash)) return undefined;
  if (typeof idempotencyKey !== 'string' || !keyPattern.test(idempotencyKey)) return undefined;
  if (typeof selected !== 'number' || typeof planned !== 'number') return undefined;
  if (!Array.isArray(disabled) || !disabled.every((kind) => typeof kind === 'string')) {
    return undefined;
  }
  const base = { manifestId, manifestHash, idempotencyKey, selected, planned, selection };
  if (runId === undefined) return { ...base, disabledKinds: disabled };
  if (typeof runId !== 'string' || !uuidPattern.test(runId)) return undefined;
  return { ...base, runId, disabledKinds: disabled };
}

/** `undefined` when there is no unfinished run; a damaged record refuses. */
export async function readPointer(directory: string): Promise<RunPointer | undefined> {
  let handle: FileHandle;
  try {
    handle = await openVerifiedFile(join(directory, 'pointer.json'), constants.O_RDONLY);
  } catch (error) {
    if (error instanceof Error && 'code' in error && error.code === 'ENOENT') return undefined;
    throw unreadable(directory);
  }
  let pointer: RunPointer | undefined;
  try {
    if ((await handle.stat()).size <= maxPointerBytes) {
      pointer = parsePointer(await handle.readFile('utf8'));
    }
  } finally {
    await handle.close();
  }
  if (pointer === undefined) throw unreadable(directory);
  return pointer;
}

export async function writePointer(directory: string, pointer: RunPointer): Promise<void> {
  await writePrivateFileAtomic(join(directory, 'pointer.json'), JSON.stringify(pointer));
}

export async function deletePointer(directory: string): Promise<void> {
  await rm(join(directory, 'pointer.json'), { force: true });
}
