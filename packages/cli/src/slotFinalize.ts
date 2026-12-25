// Closes one producer slot from its own ack cursor. `runs finalize` and every program that
// delivers a spool reach the same request, the same derived key and the same purge.
import { createHash } from 'node:crypto';

import { finalizeRun, type FinalizeRunData } from '@evidgate/sdk';

import { errnoName } from './boundedFile.js';
import { callApi } from './callApi.js';
import { createApiClient } from './client.js';
import { CliError } from './errors.js';
import { serverErrorFromResponse, transportError } from './serverError.js';
import { ProducerSpool, SpoolCorruptError, spoolCursorFileName } from './spool.js';
import { assertNoLiveWriter } from './spoolLock.js';
import { readStoppedBy, type StoppedByValue } from './spoolStopMarker.js';

import type { Bearer } from './bearer.js';
import type { CallApiDeps } from './callApi.js';
import type { ResolvedConfig } from './config.js';
import type { Io } from './redact.js';

/** `setup_error` is only ever declared by a caller; no marker or flag records it. */
export type FinalizeStoppedBy = StoppedByValue | 'setup_error';

/**
 * The derived-key namespace. Versioned and part of the pre-image, so a later change to
 * the derivation cannot silently reuse a stored key.
 */
const finalizeKeyVersion = 'evidgate.finalize-key.v1';

/** Inputs of the derived key: exactly the values a `runs finalize` request is built from. */
export interface FinalizeIdempotencyKeyInput {
  /** The `--run` value. */
  readonly runId: string;
  /** The `--producer` value. */
  readonly producerId: string;
  /** The `--shard` value, already parsed to an integer. */
  readonly shard: number;
  /** `cursor.json`'s `last_acked_sequence`. */
  readonly lastSequence: number;
  /** `cursor.json`'s `acked_count`. */
  readonly count: number;
  /** The `--manifest-hash` value. */
  readonly manifestHash: string;
  /**
   * `stopped_by`, when present (the marker or `--stopped-by`). Appended to the pre-image
   * ONLY when present, so every key derived before this field existed stays byte-identical.
   */
  readonly stoppedBy?: FinalizeStoppedBy;
}

/**
 * The derived `Idempotency-Key`: the lowercase hex SHA-256 of the UTF-8 JSON array
 * `['evidgate.finalize-key.v1', run_id, producer_id, shard, last_sequence, count,
 * manifest_hash]`, with `stopped_by` appended only when present.
 *
 * A JSON array is unambiguous (no separator can collide with a value) and the field order
 * is fixed, so two invocations with the same inputs — in this process or after a restart —
 * derive the same key, and a body that differs in any of these values never reuses it.
 * Every value the command sends feeds the key. The result is 64 hex characters, inside the
 * 128-char route limit (contracts/cli.md §11). The key carries no secret and is never
 * printed.
 */
export function deriveFinalizeIdempotencyKey(input: FinalizeIdempotencyKeyInput): string {
  const preImage = JSON.stringify([
    finalizeKeyVersion,
    input.runId,
    input.producerId,
    input.shard,
    input.lastSequence,
    input.count,
    input.manifestHash,
    ...(input.stoppedBy === undefined ? [] : [input.stoppedBy]),
  ]);
  return createHash('sha256').update(preImage, 'utf8').digest('hex');
}

export interface FinalizeProducerInput {
  readonly server: Pick<ResolvedConfig, 'apiUrl'>;
  readonly bearer: Bearer;
  readonly deps: CallApiDeps & { readonly fetch?: typeof fetch };
  /** Where the warning about a spool that could not be purged goes. */
  readonly io: Pick<Io, 'stderr'>;
  readonly spool: ProducerSpool;
  readonly runId: string;
  readonly producerId: string;
  readonly shard: number;
  readonly manifestHash: string;
  readonly keepSpool: boolean;
  /** Explicit `--stopped-by`; when absent the producer's marker is read under the lock. */
  readonly stoppedBy?: FinalizeStoppedBy;
  /** Called on the 202, before the spool is purged. */
  readonly report: (finalized: FinalizedSlot) => void;
}

export interface FinalizedSlot {
  readonly lastSequence: number;
  readonly count: number;
}

/** Closes one producer slot from its own ack cursor, under the producer lock. */
export async function finalizeProducer(input: FinalizeProducerInput): Promise<void> {
  const { spool } = input;
  await spool.withLock(
    async () => {
      const slot = await ackedSlot(input);
      const stoppedBy = input.stoppedBy ?? (await readStoppedBy(spool.directory));
      await requestFinalize(input, slot, stoppedBy);
      input.report(slot);
      // Only after a 202: a refused finalize must keep every chunk, because the run is
      // not closed and its events may still need a send.
      if (!input.keepSpool) await purgeFinalized(spool, input.io);
    },
    { requireNoLiveWriter: true },
  );
}

async function ackedSlot(input: FinalizeProducerInput): Promise<FinalizedSlot> {
  const { spool, runId, producerId } = input;
  const cursor = await spool.cursor();
  const unsent = await spool.unsentRange();
  if (unsent !== null) {
    throw new CliError(
      `refusing to finalize run ${runId} producer ${producerId}: ` +
        `unsent spooled events ${unsent.first}..${unsent.last}`,
      {
        code: 'unsent_events',
        hint: `run 'evidgate events send --run ${runId}' first, then finalize`,
      },
    );
  }
  const lastSequence = cursor.lastAckedSequence;
  const count = cursor.ackedCount;
  // `cursor.json` is the only source of both declared values, and a count larger
  // than the sequence it claims to cover cannot be a real ack prefix — it is
  // corruption, not a value worth sending. `cursor()` already checked the shape and
  // `last_acked_sequence === next_unacked_sequence - 1`; this is the remaining
  // cross-field invariant (0 <= count <= last_sequence).
  if (count > lastSequence) {
    throw new SpoolCorruptError({
      chunk: spoolCursorFileName,
      lineNumber: 1,
      reason: `acked_count (${count}) must not exceed last_acked_sequence (${lastSequence})`,
    });
  }
  return { lastSequence, count };
}

async function requestFinalize(
  input: FinalizeProducerInput,
  slot: FinalizedSlot,
  stoppedBy: FinalizeStoppedBy | undefined,
): Promise<void> {
  const { server, bearer, deps, runId, producerId, shard, manifestHash } = input;
  const { lastSequence, count } = slot;
  const idempotencyKey = deriveFinalizeIdempotencyKey({
    runId,
    producerId,
    shard,
    lastSequence,
    count,
    manifestHash,
    ...(stoppedBy === undefined ? {} : { stoppedBy }),
  });
  const client = createApiClient(server, await bearer.token(), deps.fetch ?? fetch);
  const body = {
    producer_id: producerId,
    shard,
    last_sequence: lastSequence,
    count,
    manifest_hash: manifestHash,
    ...(stoppedBy === undefined ? {} : { stopped_by: stoppedBy }),
  };
  const result = await callApi(
    (signal) =>
      finalizeRun({
        client,
        path: { r: runId },
        headers: { 'Idempotency-Key': idempotencyKey },
        // The server also reads `setup_error`, which the generated type does not list yet.
        body: body as FinalizeRunData['body'],
        signal,
      }),
    // The derived key makes a replay a no-op the server recognises, so a transport
    // failure, a 429 or a 5xx is retried with the SAME key and body.
    { policy: 'replay-safe', deps },
  );
  const response = result.response;
  if (response === undefined) {
    // A network error, a timeout or a refused redirect: the SDK returns no response.
    throw transportError(result.error);
  }
  if (!response.ok) {
    if (response.status === 401) {
      await bearer.refused();
    }
    // A 403 `producer_slot_taken`, a 422 `unknown_producer`/`manifest_invalid` and a
    // 409 therefore reach stderr as `evidgate: error <code>` with the server's
    // `request_id`, and exit 3. None of them is retried, and the hint says a re-run
    // is safe because the server arbitrates on the slot's closed marker, never on
    // the key.
    throw finalizeError(result.error, response);
  }
  if (response.status !== 202) {
    // Only a 202 means "accepted, reconcile asynchronous"; anything else 2xx is a
    // contract violation and must not be reported as a finalize.
    throw new CliError('the run finalize response was not valid', { code: 'request_failed' });
  }
}

async function purgeFinalized(spool: ProducerSpool, io: Pick<Io, 'stderr'>): Promise<void> {
  try {
    // Re-checked immediately before the recursive remove: a reporter that started
    // writing while the finalize request was in flight must not lose its spool.
    // Nothing is purged when it answers `spool_locked`.
    await assertNoLiveWriter(spool.directory);
    await spool.purge();
  } catch (error) {
    // The run IS finalized; a leftover spool is only local disk. Never fail the
    // command (exit 0) and never echo a path or the raw error text.
    const reason =
      error instanceof CliError && error.code === 'spool_locked'
        ? 'the reporter started writing again'
        : `errno ${errnoName(error)}`;
    io.stderr(
      `evidgate: warning: the run was finalized but its spool could not be purged ` +
        `(${reason}); delete the producer directory manually\n`,
    );
  }
}

/**
 * Maps a non-2xx finalize reply and adds the one hint the command owns: the server's slot
 * close makes a repeat a no-op 202, so re-running after fixing the cause is safe. The server
 * code, `request_id` and `detail:` lines are carried over untouched; this only re-wraps so
 * the hint is not lost (`ServerErrorFallback` has no hint).
 */
function finalizeError(error: unknown, response: Response): CliError {
  const mapped = serverErrorFromResponse(error, response, {
    code: 'request_failed',
    message: `the run finalize failed (HTTP ${response.status})`,
  });
  return new CliError(mapped.message, {
    code: mapped.code,
    hint: 'finalize is idempotent: fix the cause and re-run the same command',
    ...(mapped.requestId === undefined ? {} : { requestId: mapped.requestId }),
    ...(mapped.details === undefined ? {} : { details: mapped.details }),
  });
}

/**
 * A boolean switch: `undefined` is false, `true` is true, and a repetition is refused —
 * `--keep-spool --keep-spool` must not silently read as one `true`.
 */
