// Answer builders of the manual-run fixture scenario: a 2xx document and a 00 §9.2 error envelope,
// both in the corpus file format the fixture backend serves.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type { ErrorEnvelopeDetail } from '@evidgate/sdk';
import { newUuid } from '../http/random-id';
import type { FixtureEntry } from './fixture-catalog';
import { answer } from './fixture-requirement-seed';

export type VariantFor = (operation: string) => string;

interface ReplyOptions {
  readonly status?: number;
  readonly latency?: number;
  readonly headers?: Readonly<Record<string, string>>;
}

export function requestIdOf(request: HttpRequest<unknown>): string {
  return request.headers.get('X-Request-Id') ?? newUuid();
}

export function reply(
  request: HttpRequest<unknown>,
  operation: string,
  body: unknown,
  options: ReplyOptions = {},
): FixtureEntry {
  return answer(operation, body, {
    ...(options.status === undefined ? {} : { status: options.status }),
    ...(options.latency === undefined ? {} : { latency: options.latency }),
    headers: { 'X-Request-Id': requestIdOf(request), ...(options.headers ?? {}) },
  });
}

export function refuse(
  request: HttpRequest<unknown>,
  operation: string,
  status: number,
  code: string,
  details: readonly ErrorEnvelopeDetail[] = [],
  options: {
    readonly headers?: Readonly<Record<string, string>>;
    readonly retryable?: boolean;
  } = {},
): FixtureEntry {
  const requestId = requestIdOf(request);
  return answer(
    operation,
    {
      error: {
        code,
        message: 'The manual run fixture request was refused.',
        request_id: requestId,
        retryable: options.retryable ?? false,
        ...(details.length === 0 ? {} : { details }),
      },
    },
    { status, headers: { 'X-Request-Id': requestId, ...(options.headers ?? {}) } },
  );
}

/** The refusals any manual-run read or write can be told to answer, by variant name. */
export function commonRefusal(
  request: HttpRequest<unknown>,
  operation: string,
  variant: string,
): FixtureEntry | undefined {
  switch (variant) {
    case 'forbidden':
      return refuse(request, operation, 403, 'forbidden');
    case 'unauthorized':
      return refuse(request, operation, 401, 'unauthenticated');
    case 'not-found':
      return refuse(request, operation, 404, 'not_found');
    case 'rate-limited':
      return refuse(request, operation, 429, 'rate_limited', [], {
        headers: { 'Retry-After': '1' },
        retryable: true,
      });
    case 'unavailable':
      return refuse(request, operation, 503, 'unavailable', [], { retryable: true });
    case 'unavailable-retry-after':
      return refuse(request, operation, 503, 'unavailable', [], {
        headers: { 'Retry-After': '2' },
        retryable: true,
      });
    case 'idempotency-conflict':
      return refuse(request, operation, 409, 'idempotency_conflict');
    case 'closed':
      return refuse(request, operation, 409, 'manual_run_closed');
    default:
      return undefined;
  }
}
