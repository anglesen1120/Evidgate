import type { AuthoringChangeListItem, AuthoringChangeV1 } from '@evidgate/sdk';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { createIntent } from '../../../core/http/intent';
import { pendingFailure } from './pending-changes.copy';

export interface PendingApplyReplay {
  readonly ids: readonly string[];
  readonly rows: readonly AuthoringChangeListItem[];
  readonly etag: string;
  readonly key: string;
  readonly reason: string | undefined;
}

export function pendingRequestFailure(error: unknown, fallback: string): ApiError {
  return isApiRequestError(error)
    ? { ...error.error, message: pendingFailure(error.error, fallback) }
    : unexpectedFailure('pending_unexpected', fallback);
}

/**
 * Whether two selections are the same mutation intent. The order a user picked the ids in is not
 * part of the intent, so a reordered set keeps replaying the original key.
 */
export function sameSelection(left: readonly string[], right: readonly string[]): boolean {
  if (left.length !== right.length) return false;
  const remaining = new Set(right);
  for (const id of left) if (!remaining.delete(id)) return false;
  return true;
}

export function canReplayApply(error: ApiError): boolean {
  return (
    error.retryable || error.status >= 500 || error.kind === 'network' || error.kind === 'timeout'
  );
}

/** What the split dialog collects: the new items and which of them each moved case goes to. */
export interface PendingSplit {
  readonly items: readonly {
    readonly title: string;
    readonly description?: string;
    readonly priority?: 'critical' | 'high' | 'medium' | 'low';
  }[];
  readonly moves: readonly { readonly caseId: string; readonly itemIndex: number }[];
}

export function pendingDocument(
  targetId: string,
  changeType: AuthoringChangeV1['change_type'],
  payload: Record<string, unknown>,
  reason?: string,
): AuthoringChangeV1 {
  return {
    target_kind: 'checklist_item',
    target_id: targetId,
    change_type: changeType,
    payload,
    ...(reason === undefined ? {} : { reason }),
  };
}

/** One mutation intent: its key is reused only while the same ids, body and batch ETag return. */
interface KeyedIntent {
  readonly key: string;
  readonly signature: string;
}

export interface PendingKeys {
  readonly apply: (signature: string) => string;
  readonly dropApply: () => void;
  readonly queue: (signature: string) => string;
  readonly dropQueue: () => void;
  readonly discard: (id: string) => string;
  readonly dropDiscard: (id: string) => void;
  readonly reset: () => void;
}

export interface PendingRun {
  /** Starts a read, aborting the previous read: reads replace each other. */
  readonly startRead: () => AbortSignal;
  readonly ownsRead: (signal: AbortSignal) => boolean;
  /** Starts a per-call request that no sibling call aborts; `release` forgets it once settled. */
  readonly call: () => AbortSignal;
  readonly release: (signal: AbortSignal) => void;
  readonly stop: () => void;
}

export interface PendingBookkeeping {
  readonly keys: PendingKeys;
  readonly run: PendingRun;
}

export function signatureOf(
  kind: string,
  body: string,
  etag: string,
  ids: readonly string[],
): string {
  return `${kind}|${body}|${etag}|${[...ids].sort().join(',')}`;
}

export function unexpectedFailure(code: string, message: string): ApiError {
  return {
    kind: 'unexpected',
    status: 0,
    code,
    message,
    requestId: null,
    retryable: false,
    retryAfterSeconds: null,
    details: [],
  };
}

function keyedIntent(kind: string, signature: string, current: KeyedIntent | null): KeyedIntent {
  if (current !== null && current.signature === signature) return current;
  return { key: createIntent().idempotencyKey, signature };
}

/**
 * A DOM `AbortError`: our own cancellation, never a server or network outcome. A cancelled
 * mutation has an unknown delivery, so its intent key is kept and the caller retries it.
 */
export function isCancellation(value: unknown): boolean {
  return value instanceof Error && value.name === 'AbortError';
}

/**
 * The store's request bookkeeping.
 *
 * A read is replaced by the next read (`startRead` aborts the previous one), which is what keeps
 * a queue reload from racing its own earlier page. Everything else — a queue submission, an
 * apply, a discard, a checklist-facts page — is a per-call signal (`call`) that only `stop`
 * aborts, so loading a preview fact can never cancel a mutation that may already have been
 * committed: cancelling there would drop the intent key and the retry would mint a second one.
 */
export function createPendingBookkeeping(): PendingBookkeeping {
  let applyIntent: KeyedIntent | null = null;
  let queueIntent: KeyedIntent | null = null;
  const discardKeys = new Map<string, string>();
  let readController: AbortController | null = null;
  const calls = new Map<AbortSignal, AbortController>();
  const run: PendingRun = {
    startRead: () => {
      readController?.abort();
      readController = new AbortController();
      return readController.signal;
    },
    ownsRead: (signal) =>
      readController !== null && readController.signal === signal && !signal.aborted,
    call: () => {
      const controller = new AbortController();
      calls.set(controller.signal, controller);
      return controller.signal;
    },
    release: (signal) => {
      calls.delete(signal);
    },
    stop: () => {
      readController?.abort();
      readController = null;
      for (const controller of calls.values()) controller.abort();
      calls.clear();
    },
  };
  return {
    run,
    keys: {
      apply: (signature) => {
        applyIntent = keyedIntent('apply', signature, applyIntent);
        return applyIntent.key;
      },
      dropApply: () => {
        applyIntent = null;
      },
      queue: (signature) => {
        queueIntent = keyedIntent('queue', signature, queueIntent);
        return queueIntent.key;
      },
      dropQueue: () => {
        queueIntent = null;
      },
      discard: (id) => {
        const existing = discardKeys.get(id);
        if (existing !== undefined) return existing;
        const key = createIntent().idempotencyKey;
        discardKeys.set(id, key);
        return key;
      },
      dropDiscard: (id) => {
        discardKeys.delete(id);
      },
      reset: () => {
        applyIntent = null;
        queueIntent = null;
        discardKeys.clear();
      },
    },
  };
}
