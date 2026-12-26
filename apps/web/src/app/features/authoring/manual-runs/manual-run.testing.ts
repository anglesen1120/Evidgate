import type { ReleaseSummary } from '@evidgate/sdk';

import { ApiRequestError, type ApiError } from '../../../core/http/api-error';

/** The TS lib here predates Promise.withResolvers. */
export function deferred<T>() {
  const box: {
    resolve: (value: T | PromiseLike<T>) => void;
    reject: (reason?: unknown) => void;
  } = {
    resolve: () => undefined,
    reject: () => undefined,
  };
  const promise = new Promise<T>((resolve, reject) => {
    box.resolve = resolve;
    box.reject = reject;
  });
  return {
    promise,
    resolve: (value: T | PromiseLike<T>) => box.resolve(value),
    reject: (reason?: unknown) => box.reject(reason),
  };
}

export function apiRequestError(extra: Partial<ApiError>): ApiRequestError {
  return new ApiRequestError({
    kind: 'unexpected',
    status: 500,
    code: 'failed',
    message: 'Failed',
    requestId: null,
    retryable: false,
    details: [],
    retryAfterSeconds: null,
    ...extra,
  });
}

export function releaseSummary(
  id: string,
  name: string,
  state: ReleaseSummary['state'] = 'active',
): ReleaseSummary {
  return {
    release_id: id,
    name,
    state,
    created_at: '2026-11-01T00:00:00Z',
    component_count: 1,
    decision_status: null,
    decision: null,
    completeness: null,
  };
}
