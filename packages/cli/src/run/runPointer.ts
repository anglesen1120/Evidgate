// The unfinished local run of one spool and project. It is written before the create request,
// so whatever happens after it the same command replays that request and reaches the same run.
import { createHash } from 'node:crypto';
import { mkdir, rm } from 'node:fs/promises';
import { join } from 'node:path';

import { readFileBounded } from '../boundedFile.js';
import { CliError } from '../errors.js';
import { writePrivateFileAtomic } from '../writePrivateFile.js';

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

export async function preparePointerDirectory(directory: string): Promise<void> {
  await mkdir(directory, { recursive: true, mode: 0o700 });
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
  if (typeof manifestId !== 'string' || !uuidPattern.test(manifestId)) return undefined;
  if (typeof manifestHash !== 'string' || !hashPattern.test(manifestHash)) return undefined;
  if (typeof idempotencyKey !== 'string' || !keyPattern.test(idempotencyKey)) return undefined;
  if (typeof selected !== 'number' || typeof planned !== 'number') return undefined;
  if (!Array.isArray(disabled) || !disabled.every((kind) => typeof kind === 'string')) {
    return undefined;
  }
  const base = { manifestId, manifestHash, idempotencyKey, selected, planned };
  if (runId === undefined) return { ...base, disabledKinds: disabled };
  if (typeof runId !== 'string' || !uuidPattern.test(runId)) return undefined;
  return { ...base, runId, disabledKinds: disabled };
}

/** `undefined` when there is no unfinished run; a damaged record refuses. */
export async function readPointer(directory: string): Promise<RunPointer | undefined> {
  const read = await readFileBounded(join(directory, 'pointer.json'), maxPointerBytes, {
    noFollow: true,
  });
  if (!read.ok) {
    if (read.failure.kind === 'unreadable' && read.failure.errno === 'ENOENT') return undefined;
    throw unreadable(directory);
  }
  const pointer = parsePointer(new TextDecoder().decode(read.bytes));
  if (pointer === undefined) throw unreadable(directory);
  return pointer;
}

export async function writePointer(directory: string, pointer: RunPointer): Promise<void> {
  await writePrivateFileAtomic(join(directory, 'pointer.json'), JSON.stringify(pointer));
}

export async function deletePointer(directory: string): Promise<void> {
  await rm(join(directory, 'pointer.json'), { force: true });
}
