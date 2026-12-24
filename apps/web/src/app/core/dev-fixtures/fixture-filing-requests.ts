// How the tracker-filing fixture reads a request (variant token, source body) and which error it
// answers with before or instead of a filing.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type { TrackerIssueSourceDto } from '@evidgate/sdk';
import type { FixtureEntry } from './fixture-catalog';
import type { SourceResolution } from './fixture-filing-facts';
import { COMMON_ERRORS, type ErrorShape } from './fixture-filing-state';
import { failureEntry, tokenRefusal } from './fixture-tracker-state';

export function normalize(variant: string): string {
  return variant.trim().replace(/_/g, '-').toLowerCase();
}

export function stringOf(value: unknown): string | null {
  return typeof value === 'string' && value !== '' ? value : null;
}

export function parseSource(raw: unknown): TrackerIssueSourceDto | null {
  if (typeof raw !== 'object' || raw === null || Array.isArray(raw)) return null;
  const record = raw as Record<string, unknown>;
  const manualRaw = record['manual_result_id'];
  if (manualRaw != null) {
    return typeof manualRaw === 'string' && manualRaw !== ''
      ? { manual_result_id: manualRaw }
      : null;
  }
  const runId = stringOf(record['run_id']);
  const executionKey = stringOf(record['execution_key']);
  const attemptNo = record['attempt_no'];
  if (runId === null || executionKey === null) return null;
  if (typeof attemptNo !== 'number' || !Number.isInteger(attemptNo) || attemptNo < 1) return null;
  return { run_id: runId, execution_key: executionKey, attempt_no: attemptNo };
}

function errorEntry(
  operation: string,
  request: HttpRequest<unknown>,
  shape: ErrorShape,
): FixtureEntry {
  const headers = shape.retryAfter === undefined ? {} : { 'Retry-After': shape.retryAfter };
  return failureEntry(
    operation,
    request,
    shape.status,
    shape.code,
    [],
    headers,
    shape.retryable ?? false,
  );
}

export function forcedError(
  operation: string,
  variant: string,
  request: HttpRequest<unknown>,
): FixtureEntry | undefined {
  const refusal = tokenRefusal(operation, variant, request, true);
  if (refusal !== undefined) return refusal;
  const shape = COMMON_ERRORS[variant];
  return shape === undefined ? undefined : errorEntry(operation, request, shape);
}

export function sourceFailure(
  operation: string,
  request: HttpRequest<unknown>,
  resolution: Extract<SourceResolution, { ok: false }>,
): FixtureEntry {
  if (resolution.reason === 'not_failed') {
    return failureEntry(operation, request, 422, 'tracker_source_not_failed');
  }
  if (resolution.reason === 'superseded') {
    return failureEntry(operation, request, 422, 'tracker_source_superseded');
  }
  return failureEntry(operation, request, 404, 'not_found');
}

export function badBody(
  operation: string,
  request: HttpRequest<unknown>,
  path: string,
): FixtureEntry {
  return failureEntry(operation, request, 422, 'request_invalid', [
    { path, reason: 'invalid_type' },
  ]);
}
