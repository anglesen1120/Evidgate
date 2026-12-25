// Answer builders of the generated-scripts fixture scenario: the API error envelope, the shared
// refusal variants every operation answers by name, and a lost answer (status 0) for writes.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type { ErrorEnvelopeDetail } from '@evidgate/sdk';
import { newUuid } from '../http/random-id';
import type { FixtureEntry } from './fixture-catalog';
import { answer } from './fixture-requirement-seed';

const IDEMPOTENCY_CONFLICT_MESSAGE =
  'This Idempotency-Key was already used for a different request.';
const PRECONDITION_FAILED_MESSAGE =
  'The script changed since it was read; reload it and try again.';

export function failure(
  request: HttpRequest<unknown>,
  operation: string,
  status: number,
  code: string,
  message: string,
  details: readonly ErrorEnvelopeDetail[] = [],
  headers: Readonly<Record<string, string>> = {},
  retryable = false,
): FixtureEntry {
  const requestId = request.headers.get('X-Request-Id') ?? newUuid();
  return answer(
    operation,
    {
      error: {
        code,
        message,
        request_id: requestId,
        retryable,
        ...(details.length === 0 ? {} : { details }),
      },
    },
    { status, headers: { 'X-Request-Id': requestId, ...headers } },
  );
}

/** A 422 (or 400 for a missing header) request_invalid envelope with one offending detail. */
export function unprocessable(
  request: HttpRequest<unknown>,
  operation: string,
  path: string,
  reason: string,
  status = 422,
): FixtureEntry {
  return failure(request, operation, status, 'request_invalid', 'The request is invalid.', [
    { path, reason },
  ]);
}

/** A 412 precondition_failed naming the script version the write raced against. */
export function preconditionFailed(
  request: HttpRequest<unknown>,
  operation: string,
  currentVersion: number,
): FixtureEntry {
  return failure(request, operation, 412, 'precondition_failed', PRECONDITION_FAILED_MESSAGE, [
    { path: '/version', reason: String(currentVersion) },
  ]);
}

export function invalidTransition(
  request: HttpRequest<unknown>,
  operation: string,
  message: string,
  details: readonly ErrorEnvelopeDetail[] = [],
): FixtureEntry {
  return failure(request, operation, 409, 'invalid_transition', message, details);
}

/** A 409 idempotency_conflict, the answer to a key replayed for a different request. */
export function idempotencyConflict(
  request: HttpRequest<unknown>,
  operation: string,
): FixtureEntry {
  return failure(request, operation, 409, 'idempotency_conflict', IDEMPOTENCY_CONFLICT_MESSAGE);
}

/**
 * The shared refusal variants every operation answers: `unauthorized`, `forbidden` (naming the real
 * permission), `not-found`, `rate-limited` (Retry-After), `unavailable` (request id and Retry-After)
 * and, when the operation has a version to name, `precondition-failed`. Any other name is no answer
 * here, and the operation decides whether it knows the variant.
 */
export function refusalFor(
  request: HttpRequest<unknown>,
  operation: string,
  variant: string,
  forbiddenMessage: string,
  currentVersion?: number,
): FixtureEntry | undefined {
  switch (variant) {
    case 'unauthorized':
      return failure(
        request,
        operation,
        401,
        'unauthenticated',
        'Your session has expired; sign in again.',
      );
    case 'forbidden':
      return failure(request, operation, 403, 'forbidden', forbiddenMessage);
    case 'not-found':
      return failure(request, operation, 404, 'not_found', 'The generated script was not found.');
    case 'rate-limited':
      return failure(
        request,
        operation,
        429,
        'rate_limited',
        'Too many requests; retry after 30 seconds.',
        [],
        { 'Retry-After': '30' },
        true,
      );
    case 'unavailable':
      return failure(
        request,
        operation,
        503,
        'unavailable',
        'The service is busy; retry after 15 seconds.',
        [],
        { 'Retry-After': '15' },
        true,
      );
    case 'precondition-failed':
      return currentVersion === undefined
        ? undefined
        : preconditionFailed(request, operation, currentVersion);
    default:
      return undefined;
  }
}

/** The answer of a write whose outcome was lost on the wire: status 0, no body. */
export function lostEntry(request: HttpRequest<unknown>, operation: string): FixtureEntry {
  const requestId = request.headers.get('X-Request-Id') ?? newUuid();
  return answer(operation, undefined, { status: 0, headers: { 'X-Request-Id': requestId } });
}

/** The 422 hash_mismatch detail of an approve whose content_hash is not the stored hash. */
export function hashMismatch(request: HttpRequest<unknown>, operation: string): FixtureEntry {
  return unprocessable(request, operation, '/content_hash', 'hash_mismatch');
}

/** A 409 stability_insufficient with the one blocking reason, limit/actual when a run count decides. */
export function stabilityInsufficient(
  request: HttpRequest<unknown>,
  operation: string,
  reason: string,
  limit?: number,
  actual?: number,
): FixtureEntry {
  return failure(
    request,
    operation,
    409,
    'stability_insufficient',
    'The generated script does not meet the activation policy.',
    [
      {
        path: '/stability',
        reason,
        ...(limit === undefined ? {} : { limit }),
        ...(actual === undefined ? {} : { actual }),
      },
    ],
  );
}
