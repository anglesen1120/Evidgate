// The one Idempotency-Key rule every manual-run write shares: the same key with the same body
// replays the stored answer, with a different body answers 409, and a `lost-once` variant stores
// the answer but answers 503 once so the client must retry with the same key.
//
// Dev-only, like the rest of `core/dev-fixtures`.

import type { HttpRequest } from '@angular/common/http';
import type { FixtureEntry } from './fixture-catalog';
import { refuse, reply, type VariantFor } from './fixture-manual-run-answers';
import type { ManualRunState, StoredAnswer } from './fixture-manual-run-state';
import { objectBody } from './fixture-requirements';

export function canonicalBody(value: unknown): string {
  if (value === null || typeof value !== 'object') return JSON.stringify(value);
  if (Array.isArray(value)) return '[' + value.map(canonicalBody).join(',') + ']';
  const record = value as Readonly<Record<string, unknown>>;
  const keys = Object.keys(record).sort();
  return (
    '{' + keys.map((key) => JSON.stringify(key) + ':' + canonicalBody(record[key])).join(',') + '}'
  );
}

export interface KeyedOptions {
  readonly operation: string;
  readonly scope: string;
  readonly variant: string;
  /** Marks a variant that must answer 503 after applying the write. */
  readonly lostOnce?: boolean;
}

/**
 * Applies one idempotent write. `produce` runs only on the first use of the key; a replay answers
 * the stored status and body. A missing key is refused 400 before anything runs.
 */
export function keyedWrite(
  state: ManualRunState,
  request: HttpRequest<unknown>,
  options: KeyedOptions,
  produce: () => StoredAnswer,
): FixtureEntry {
  const key = request.headers.get('Idempotency-Key');
  if (key === null || key.trim() === '') {
    return refuse(request, options.operation, 400, 'request_invalid', [
      { path: '/Idempotency-Key', reason: 'required' },
    ]);
  }
  const mapKey = options.scope + '|' + key;
  const canonical = canonicalBody(request.body === null ? objectBody(request) : request.body);
  const existing = state.keys.get(mapKey);
  if (existing !== undefined) {
    if (existing.canonical !== canonical) {
      return refuse(request, options.operation, 409, 'idempotency_conflict');
    }
    return replayAnswer(request, options.operation, existing.answer);
  }
  const answer = produce();
  state.keys.set(mapKey, { canonical, answer });
  if (options.lostOnce) {
    return refuse(request, options.operation, 503, 'unavailable', [], { retryable: true });
  }
  return replayAnswer(request, options.operation, answer);
}

/** A replay keeps the stored status and body; the `X-Request-Id` of this request stays current. */
function replayAnswer(
  request: HttpRequest<unknown>,
  operation: string,
  answer: StoredAnswer,
): FixtureEntry {
  return reply(request, operation, answer.body, {
    status: answer.status,
    ...(answer.headers === undefined ? {} : { headers: answer.headers }),
  });
}

export function variantOf(variantFor: VariantFor, operation: string): string {
  return variantFor(operation).replace(/_/g, '-');
}
