// The error envelopes of the test-report fixture scenario and the session variants that select them.
//
// Dev-only, like the rest of `core/dev-fixtures`.

import type { HttpRequest } from '@angular/common/http';
import type { ErrorEnvelopeDetail } from '@evidgate/sdk';
import { newUuid } from '../http/random-id';
import type { FixtureEntry } from './fixture-catalog';
import { answer } from './fixture-requirement-seed';

export function reportFailure(
  request: HttpRequest<unknown>,
  operation: string,
  status: number,
  code: string,
  details: readonly ErrorEnvelopeDetail[] = [],
  headers: Record<string, string> = {},
  retryable = false,
): FixtureEntry {
  const requestId = request.headers.get('X-Request-Id') ?? newUuid();
  return answer(
    operation,
    {
      error: {
        code,
        message: 'The report fixture request was refused.',
        request_id: requestId,
        retryable,
        ...(details.length === 0 ? {} : { details }),
      },
    },
    { status, headers: { 'X-Request-Id': requestId, ...headers } },
  );
}

interface Refusal {
  readonly status: number;
  readonly code: string;
  readonly details?: readonly ErrorEnvelopeDetail[];
  /** Seconds of `Retry-After`; only a refusal that states it is retryable. */
  readonly retryAfter?: string;
}

function invalid(path: string, reason: string): Refusal {
  return { status: 422, code: 'request_invalid', details: [{ path, reason }] };
}

const UNAUTHENTICATED: Refusal = { status: 401, code: 'unauthenticated' };
const RATE_LIMITED: Refusal = { status: 429, code: 'rate_limited', retryAfter: '1' };
const UNAVAILABLE: Refusal = { status: 503, code: 'unavailable', retryAfter: '2' };
const TOO_LARGE: Refusal = { status: 413, code: 'payload_too_large' };
const PDF_LIMIT: Refusal = {
  status: 422,
  code: 'report_pdf_limit_exceeded',
  details: [{ reason: 'pdf_rows' }],
};
const UNRENDERABLE: Refusal = { status: 422, code: 'report_unrenderable' };
const UNSUPPORTED_FORMAT = invalid('/format', 'unsupported_format');

const REFUSALS: ReadonlyMap<string, Refusal> = new Map([
  ['forbidden', { status: 403, code: 'forbidden' }],
  ['project-scope-mismatch', { status: 403, code: 'project_scope_mismatch' }],
  ['unauthorized', UNAUTHENTICATED],
  ['unauthenticated', UNAUTHENTICATED],
  ['not-found', { status: 404, code: 'not_found' }],
  ['rate-limited', RATE_LIMITED],
  ['retry-after', RATE_LIMITED],
  ['unavailable', UNAVAILABLE],
  ['error', UNAVAILABLE],
  ['conflict', { status: 409, code: 'conflict' }],
  ['idempotency-conflict', { status: 409, code: 'idempotency_conflict' }],
  ['too-large', TOO_LARGE],
  ['payload-too-large', TOO_LARGE],
  ['invalid', invalid('/limit', 'out_of_range')],
  ['invalid-cursor', invalid('cursor', 'invalid_cursor')],
  ['invalid-limit', invalid('limit', 'out_of_range')],
  ['unknown-selection', invalid('/selected_ids', 'unknown_selection')],
  ['release-not-active', invalid('/selected_ids', 'release_not_active')],
  ['out-of-range', invalid('/selected_ids', 'out_of_range')],
  ['unsupported-scope', invalid('/scope_kind', 'unsupported_scope')],
  ['unsupported-section', invalid('/sections/0', 'unsupported_section')],
  ['pdf-limit-exceeded', PDF_LIMIT],
  ['report-pdf-limit-exceeded', PDF_LIMIT],
  ['unrenderable', UNRENDERABLE],
  ['report-unrenderable', UNRENDERABLE],
  ['unsupported-format', UNSUPPORTED_FORMAT],
  ['unknown-format', UNSUPPORTED_FORMAT],
  [
    'missing-key',
    {
      status: 400,
      code: 'request_invalid',
      details: [{ path: '/Idempotency-Key', reason: 'required' }],
    },
  ],
]);

export function reportRefusal(
  request: HttpRequest<unknown>,
  operation: string,
  variant: string,
): FixtureEntry | undefined {
  const refusal = REFUSALS.get(variant.replace(/_/g, '-'));
  if (refusal === undefined) return undefined;
  const { status, code, details, retryAfter } = refusal;
  const headers: Record<string, string> =
    retryAfter === undefined ? {} : { 'Retry-After': retryAfter };
  return reportFailure(
    request,
    operation,
    status,
    code,
    details,
    headers,
    retryAfter !== undefined,
  );
}
