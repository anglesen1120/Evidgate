// Turning the job's spool into what may leave the host: each untrusted line is validated, every
// string is redacted, the lease's own fields are stamped on it and placeholder artifact ids are
// replaced. A line that cannot be made clean refuses the whole spool.
import {
  createEnvelopeValidator,
  maxBatchBytes,
  overheadBytes,
  redact,
  type ProducerSpool,
  type SpoolEvent,
} from '@evidgate/cli/shared';

import { isRecord, type ClaimedJob } from '../claim.js';

import type { Collection } from './types.js';

const maxDepth = 64;
const maxFields = 4096;
const flushLines = 500;

export interface RewriteContext {
  readonly claim: ClaimedJob;
  readonly runId: string;
  readonly collection: Collection;
}

export interface TestSummary {
  /** A finished test whose outcome is a failure, including a pass where failure was expected. */
  readonly failed: boolean;
  /** A `test.started` that never saw its `test.finished`. */
  readonly unfinished: boolean;
}

export type CopyResult =
  | { readonly kind: 'copied'; readonly count: number; readonly summary: TestSummary }
  | { readonly kind: 'refused' };

let validator: ((line: string, sequence: number) => void) | undefined;

/** The one envelope validator; compiling the packaged schema is the expensive part. */
export function envelopeValidator(): (line: string, sequence: number) => void {
  validator ??= createEnvelopeValidator();
  return validator;
}

/**
 * Copies every spool line into the agent-private outbound spool, one validated and rewritten
 * line at a time. A line that fails the checks stops the copy: the caller discards what was
 * written and finalizes with nothing.
 */
export async function copyEvents(
  events: AsyncIterable<SpoolEvent>,
  outbound: ProducerSpool,
  ctx: RewriteContext,
): Promise<CopyResult> {
  const tracker = createTestTracker();
  const branch = events[Symbol.asyncIterator]();
  const pending: string[] = [];
  let count = 0;
  let refusedLine = false;
  try {
    for (;;) {
      const pulled = await pull(branch);
      if (pulled === undefined) {
        refusedLine = true;
        break;
      }
      if (pulled.done === true) {
        break;
      }
      count += 1;
      let rewritten: { readonly line: string; readonly event: Record<string, unknown> };
      try {
        rewritten = rewriteEvent(pulled.value.line, count, ctx);
      } catch {
        refusedLine = true;
        break;
      }
      tracker.observe(rewritten.event);
      pending.push(rewritten.line);
      if (pending.length >= flushLines) {
        await outbound.append(pending.splice(0));
      }
    }
  } finally {
    // The spool iterator owns an open chunk descriptor; close it on every exit.
    await closeBranch(branch);
  }
  if (refusedLine) {
    return { kind: 'refused' };
  }
  if (pending.length > 0) {
    await outbound.append(pending);
  }
  return { kind: 'copied', count, summary: tracker.summary() };
}

async function closeBranch(branch: AsyncIterator<SpoolEvent>): Promise<void> {
  try {
    await branch.return?.();
  } catch {
    // A branch that already failed has nothing left to close.
  }
}

/** One pull from the untrusted spool; a read error (corrupt chunk, gap) refuses the spool. */
async function pull(
  branch: AsyncIterator<SpoolEvent>,
): Promise<IteratorResult<SpoolEvent> | undefined> {
  try {
    return await branch.next();
  } catch {
    return undefined;
  }
}

/**
 * One line, safe to send: the schema accepts it, it belongs to this producer and run, every
 * string (value and key) is redacted and the result still validates, and the lease's fields
 * are the claim's own.
 */
export function rewriteEvent(
  raw: string,
  sequence: number,
  ctx: RewriteContext,
): { readonly line: string; readonly event: Record<string, unknown> } {
  const source = parseLine(raw, sequence, ctx);
  const redacted = redactJson(source, 0);
  if (!isRecord(redacted)) {
    throw refused();
  }
  const attempt = redacted['attempt_no'];
  if (typeof attempt !== 'number') {
    throw refused();
  }
  const event: Record<string, unknown> = {
    ...redacted,
    sequence,
    job_id: ctx.claim.jobId,
    epoch: ctx.claim.epoch,
    attempt_no: attempt + ctx.claim.attemptOffset,
  };
  applyArtifacts(event, ctx.collection);
  applyExt(event, ctx.collection);
  const line = JSON.stringify(event);
  if (Buffer.byteLength(line, 'utf8') + overheadBytes > maxBatchBytes) {
    throw refused();
  }
  validateLine(line, sequence);
  return { line, event };
}

/** Parses and schema-checks the raw line, refusing anything that is not this producer's. */
function parseLine(raw: string, sequence: number, ctx: RewriteContext): Record<string, unknown> {
  let parsed: unknown;
  try {
    parsed = JSON.parse(raw);
  } catch {
    throw refused();
  }
  if (!isRecord(parsed)) {
    throw refused();
  }
  if (parsed['producer_id'] !== ctx.claim.producerId) {
    throw refused();
  }
  const declaredRun = parsed['run_id'];
  if (declaredRun !== undefined && declaredRun !== ctx.runId) {
    throw refused();
  }
  validateLine(raw, sequence);
  return parsed;
}

function validateLine(line: string, sequence: number): void {
  try {
    envelopeValidator()(line, sequence);
  } catch {
    throw refused();
  }
}

/** Redacts every string, keys included, rebuilding plain objects so a hostile key stays data. */
function redactJson(value: unknown, depth: number): unknown {
  if (depth > maxDepth) {
    throw refused();
  }
  if (typeof value === 'string') {
    return redact(value);
  }
  if (Array.isArray(value)) {
    return value.map((item) => redactJson(item, depth + 1));
  }
  if (!isRecord(value)) {
    return value;
  }
  const entries = Object.entries(value);
  if (entries.length > maxFields) {
    throw refused();
  }
  return Object.fromEntries(
    entries.map(([key, item]) => [redact(key), redactJson(item, depth + 1)] as const),
  );
}

/** Replaces placeholder artifact ids; unknown or skipped ones are dropped. */
function applyArtifacts(event: Record<string, unknown>, collection: Collection): void {
  const ids = event['artifact_ids'];
  if (ids === undefined) {
    return;
  }
  if (!Array.isArray(ids)) {
    throw refused();
  }
  const mapped: string[] = [];
  for (const id of ids) {
    if (typeof id !== 'string') {
      throw refused();
    }
    const outcome = collection.artifacts.get(id);
    if (outcome !== undefined && 'artifactId' in outcome) {
      mapped.push(outcome.artifactId);
    }
  }
  if (mapped.length === 0) {
    delete event['artifact_ids'];
  } else {
    event['artifact_ids'] = mapped;
  }
}

/** Drops `capability` (an agent token may not register one) and maps attachment records. */
function applyExt(event: Record<string, unknown>, collection: Collection): void {
  const ext = event['ext'];
  if (!isRecord(ext)) {
    return;
  }
  const next: Record<string, unknown> = { ...ext };
  delete next['capability'];
  if (next['attachments'] !== undefined) {
    const records = next['attachments'];
    if (!Array.isArray(records)) {
      throw refused();
    }
    next['attachments'] = records.map((record) => mapAttachment(record, collection));
  }
  event['ext'] = next;
}

/** One reporter attachment record: a real id stays, a placeholder is replaced or marked skipped. */
function mapAttachment(record: unknown, collection: Collection): unknown {
  if (!isRecord(record)) {
    throw refused();
  }
  const id = record['artifact_id'];
  if (id === undefined) {
    return record;
  }
  if (typeof id !== 'string') {
    throw refused();
  }
  const outcome = collection.artifacts.get(id);
  if (outcome !== undefined && 'artifactId' in outcome) {
    return { ...record, artifact_id: outcome.artifactId };
  }
  const code = outcome !== undefined && 'skipped' in outcome ? outcome.skipped : 'not_uploaded';
  const next: Record<string, unknown> = { ...record, outcome: 'skipped', code };
  delete next['artifact_id'];
  return next;
}

/** Which tests of the job failed or never finished, from the rewritten events alone. */
export function createTestTracker(): {
  observe(event: Record<string, unknown>): void;
  summary(): TestSummary;
} {
  const started = new Set<string>();
  const finished = new Set<string>();
  // Per test, its highest attempt: a test that passed on retry did not fail the job.
  const last = new Map<unknown, { readonly attempt: number; readonly failed: boolean }>();
  return {
    observe(event) {
      const type = event['type'];
      const key = attemptKey(event);
      if (key === undefined) {
        return;
      }
      if (type === 'test.started') {
        started.add(key);
      } else if (type === 'test.finished') {
        finished.add(key);
        const attempt = Number(event['attempt_no']);
        if (attempt >= (last.get(event['execution_key'])?.attempt ?? 0)) {
          last.set(event['execution_key'], { attempt, failed: isFailure(event) });
        }
      }
    },
    summary() {
      let unfinished = false;
      for (const key of started) {
        if (!finished.has(key)) {
          unfinished = true;
        }
      }
      return { failed: [...last.values()].some((test) => test.failed), unfinished };
    },
  };
}

function attemptKey(event: Record<string, unknown>): string | undefined {
  const key = event['execution_key'];
  const attempt = event['attempt_no'];
  if (typeof key !== 'string' || typeof attempt !== 'number') {
    return undefined;
  }
  return `${key}\u0000${String(attempt)}`;
}

/** `passed` where failure was expected is a failure; an expected `failed` is not. */
function isFailure(event: Record<string, unknown>): boolean {
  const status = event['status'];
  const ext = event['ext'];
  const expectedFailure = isRecord(ext) && ext['xfail'] === true;
  if (status === 'passed') {
    return expectedFailure;
  }
  if (status === 'failed' && expectedFailure) {
    return false;
  }
  return status === 'failed' || status === 'timedOut' || status === 'interrupted';
}

class LineRefused extends Error {
  constructor() {
    super('spool line refused');
    this.name = 'LineRefused';
  }
}

function refused(): LineRefused {
  return new LineRefused();
}
