// Test doubles of the sample step specs: server answers taken from the fixture corpus.

import type { EvidenceRevision, RunAttemptPage, RunStateDto } from '@evidgate/sdk';

import attempts from '../../../../../../../fixtures/web-api/run-attempts/input.json';
import failed from '../../../../../../../fixtures/web-api/run-decision-evaluated-fail-missing-shard/input.json';
import pending from '../../../../../../../fixtures/web-api/run-decision/input.json';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { runState } from '../onboarding.store.test-support';

export const PENDING_DECISION: unknown = pending.body;
export const FAILED_DECISION: unknown = failed.body;

export function attemptPage(): RunAttemptPage {
  return attempts.body as RunAttemptPage;
}

export function runIn(state: RunStateDto['state']): RunStateDto {
  return { ...runState('r-1', null), state };
}

export function revisionRow(revisionNo: number): EvidenceRevision {
  return {
    revision_no: revisionNo,
    created_at: '2026-10-20T08:04:00Z',
    completeness: 'complete',
    missing: [],
    evaluation_id: null,
  };
}

export function failure(
  kind: ApiError['kind'],
  status: number,
  retryAfterSeconds: number | null = null,
): ApiRequestError {
  return new ApiRequestError({
    kind,
    status,
    code: kind,
    message: `${kind} (test)`,
    requestId: 'req-1',
    retryable: status === 429 || status === 503,
    details: [],
    retryAfterSeconds,
  });
}

export function deferred<T>(): { promise: Promise<T>; resolve: (value: T) => void } {
  let resolve: (value: T) => void = () => undefined;
  const promise = new Promise<T>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}
