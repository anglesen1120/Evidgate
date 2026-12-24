// Validation of a tracker import or preview body against the connection's offered resources and
// the fixture's cursor shape. The same checks answer both routes, as the contract says they do.
import type { ErrorEnvelopeDetail, TrackerConnectionDto } from '@evidgate/sdk';
import type { FixtureEntry } from './fixture-catalog';
import { failureEntry, invalidEntry } from './fixture-tracker-state';

export interface TrackerImportBody {
  readonly resourceId: string;
  readonly query: string | null;
  readonly cursor: string | null;
}

export type ImportValidation =
  | { readonly ok: true; readonly value: TrackerImportBody }
  | {
      readonly ok: false;
      readonly status: number;
      readonly details: readonly ErrorEnvelopeDetail[];
    };

const STRING_FIELDS = [
  'resource_id',
  'query',
  'project_ref',
  'epic_ref',
  'cycle_ref',
  'bug_label',
  'acceptance_field',
  'cursor',
] as const;

const MAX_FIELD_LENGTH = 200;

function stringField(
  body: Record<string, unknown>,
  field: (typeof STRING_FIELDS)[number],
): { ok: true; value: string | null } | { ok: false; detail: ErrorEnvelopeDetail } {
  const raw = body[field];
  if (raw === undefined || raw === null) return { ok: true, value: null };
  if (typeof raw !== 'string') {
    return { ok: false, detail: { path: `/${field}`, reason: 'invalid_type' } };
  }
  if (raw.length > MAX_FIELD_LENGTH) {
    return { ok: false, detail: { path: `/${field}`, reason: 'string_too_long' } };
  }
  return { ok: true, value: raw };
}

export function validateImportBody(
  connection: TrackerConnectionDto,
  offered: readonly string[],
  raw: unknown,
  boundResource: string | null,
): ImportValidation {
  const body: Record<string, unknown> =
    typeof raw === 'object' && raw !== null && !Array.isArray(raw)
      ? Object.fromEntries(Object.entries(raw))
      : {};
  if (JSON.stringify(body).length > 4096) {
    return { ok: false, status: 413, details: [] };
  }
  const fields: Partial<Record<(typeof STRING_FIELDS)[number], string | null>> = {};
  for (const field of STRING_FIELDS) {
    const parsed = stringField(body, field);
    if (!parsed.ok) return { ok: false, status: 422, details: [parsed.detail] };
    fields[field] = parsed.value;
  }
  const resourceId = fields.resource_id ?? '';
  if (resourceId === '' || !offered.includes(resourceId)) {
    return { ok: false, status: 422, details: [{ path: '/resource_id', reason: 'not_offered' }] };
  }
  if (
    connection.provider === 'jira_cloud' &&
    boundResource !== null &&
    boundResource !== resourceId
  ) {
    return { ok: false, status: 422, details: [{ path: '/resource_id', reason: 'not_offered' }] };
  }
  const query = fields.query ?? null;
  if (connection.provider === 'linear' && query !== null && query.trim() !== '') {
    return { ok: false, status: 422, details: [{ path: '/query', reason: 'invalid_filter' }] };
  }
  const cursor = fields.cursor ?? null;
  if (cursor !== null && cursor !== '' && !/^(preview|import):\d+$/.test(cursor)) {
    return { ok: false, status: 422, details: [{ path: 'cursor', reason: 'invalid_cursor' }] };
  }
  return { ok: true, value: { resourceId, query, cursor: cursor === '' ? null : cursor } };
}

/** The index a cursor resumes from, or -1 when it names a page the fixture cannot serve. */
export function cursorIndex(cursor: string | null, length: number): number {
  if (cursor === null) return 0;
  const match = /^[a-z]+:(\d+)$/.exec(cursor);
  const index = match?.[1] === undefined ? -1 : Number(match[1]);
  return Number.isInteger(index) && index >= 0 && index < Math.max(length, 1) ? index : -1;
}

/** Refusals the import and preview bodies carry by variant token (not-offered, filter, cursor). */
export function bodyRefusal(
  operation: string,
  variant: string,
  request: { headers: { get(name: string): string | null } },
): FixtureEntry | undefined {
  if (variant === 'not-offered')
    return invalidEntry(operation, request, '/resource_id', 'not_offered');
  if (variant === 'invalid-filter')
    return invalidEntry(operation, request, '/query', 'invalid_filter');
  if (variant === 'invalid-cursor')
    return invalidEntry(operation, request, 'cursor', 'invalid_cursor');
  return undefined;
}

/** A body validation failure: 413 for the size cap, 422 request_invalid with the details otherwise. */
export function bodyFailure(
  operation: string,
  request: { headers: { get(name: string): string | null } },
  status: number,
  details: readonly { path?: string; reason: string }[],
): FixtureEntry {
  if (status === 413) return failureEntry(operation, request, 413, 'payload_too_large');
  const normalized = details.map((detail) => ({
    ...(detail.path === undefined ? {} : { path: detail.path }),
    reason: detail.reason,
  }));
  return failureEntry(operation, request, status, 'request_invalid', normalized);
}
