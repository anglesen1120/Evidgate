// Variant parsing and the mutable state of the tracker-connection fixture. The connection state per
// provider can be seeded from the `listTrackerConnections` variant (for example
// `jira-active,linear-needs-reauth`) and then changes as the app connects, imports and disconnects.
import type {
  ErrorEnvelopeDetail,
  TrackerConnectionDto,
  TrackerSyncStatusDto,
} from '@evidgate/sdk';
import { newUuid } from '../http/random-id';
import { answer } from './fixture-requirement-seed';
import type { FixtureEntry } from './fixture-catalog';
import { JIRA_SCOPES, LINEAR_SCOPES, neverSynced, seededSyncStatus } from './fixture-tracker-seed';

export type TrackerProviderKey = TrackerConnectionDto['provider'];

export type ProviderState = 'none' | 'active' | 'needs_reauth' | 'disconnected' | 'pending';

export interface ProviderSlot {
  /** The stored connection, or null when the project never connected this provider. */
  connection: TrackerConnectionDto | null;
  /** Authorize ran and the browser was sent to consent; the next connection list completes it. */
  pending: boolean;
  /** Write consent ran; the next connection list marks the connection able to create issues. */
  pendingWrite: boolean;
  sync: TrackerSyncStatusDto;
  /** The Jira site bound by the first import, or the Linear team chosen last. */
  boundResource: string | null;
  /** Issue keys already written, so a repeated import reports them unchanged. */
  importedKeys: Set<string>;
  /** An import left a resumable cursor; the next import call continues from it. */
  stoppedAt: number | null;
}

export interface ProjectTrackers {
  variant: string;
  reader: boolean;
  /** Per provider, whether write consent is on once the connection is active. */
  filing: Readonly<Record<TrackerProviderKey, boolean>>;
  slots: Record<TrackerProviderKey, ProviderSlot>;
}

/** The provider slot one connection id names, or null for an id this fixture never issues. */
export function slotOfConnection(
  store: ProjectTrackers,
  connectionId: string,
): { provider: TrackerProviderKey; slot: ProviderSlot } | null {
  const provider = PROVIDERS.find((key) => PROVIDER_IDS[key] === connectionId);
  return provider === undefined ? null : { provider, slot: store.slots[provider] };
}

export const PROVIDERS: readonly TrackerProviderKey[] = ['jira_cloud', 'linear'];

export const PROVIDER_IDS: Readonly<Record<TrackerProviderKey, string>> = {
  jira_cloud: '018f0000-0000-7000-8000-0000000013f1',
  linear: '018f0000-0000-7000-8000-0000000013f2',
};

const SINGLE_STATES: Readonly<Record<string, ProviderState>> = {
  none: 'none',
  active: 'active',
  'needs-reauth': 'needs_reauth',
  needs_reauth: 'needs_reauth',
  disconnected: 'disconnected',
};

const FLAGS: Readonly<Record<string, true>> = {
  empty: true,
  reader: true,
  forbidden: true,
  unauthorized: true,
  unauthenticated: true,
  'not-found': true,
  'rate-limited': true,
  unavailable: true,
  loading: true,
  'connection-exists': true,
  'provider-unavailable': true,
  'reauth-required': true,
  'selection-required': true,
  'not-offered': true,
  'invalid-filter': true,
  'payload-too-large': true,
};

export interface ParsedConnectionsVariant {
  readonly states: Readonly<Record<TrackerProviderKey, ProviderState>>;
  /** Per provider, whether its active connection may file issues (capabilities.create_issue). */
  readonly filing: Readonly<Record<TrackerProviderKey, boolean>>;
  readonly reader: boolean;
  readonly loading: boolean;
}

const FILING_TOKEN =
  /^(jira|jira-cloud|linear)-(may-file|filing|create-issue|issues-on|read-only|no-filing)$/;

const FILING_TRUE: Readonly<Record<string, true>> = {
  'may-file': true,
  filing: true,
  'create-issue': true,
  'issues-on': true,
};

const FILING_FALSE: Readonly<Record<string, true>> = {
  'read-only': true,
  'no-filing': true,
};

/** Reads `jira-disconnected,linear-active` style tokens; unknown tokens are ignored. */
export function parseConnectionsVariant(raw: string): ParsedConnectionsVariant {
  // The default screen shows one active Jira connection beside a not-connected Linear one.
  const states: Record<TrackerProviderKey, ProviderState> = {
    jira_cloud: 'active',
    linear: 'none',
  };
  const filing: Record<TrackerProviderKey, boolean> = { jira_cloud: false, linear: false };
  let reader = false;
  let loading = false;
  for (const rawToken of raw.split(',')) {
    const token = rawToken.trim().replace(/_/g, '-');
    if (token === '') continue;
    if (token === 'empty') {
      states.jira_cloud = 'none';
      states.linear = 'none';
      filing.jira_cloud = false;
      filing.linear = false;
      continue;
    }
    if (token === 'filing' || token === 'may-file' || token === 'create-issue') {
      filing.jira_cloud = true;
      filing.linear = true;
      continue;
    }
    if (token === 'no-filing' || token === 'read-only') {
      filing.jira_cloud = false;
      filing.linear = false;
      continue;
    }
    if (token === 'reader') {
      reader = true;
      continue;
    }
    if (token === 'loading') {
      loading = true;
      continue;
    }
    if (FLAGS[token]) continue;
    const prefixed = /^(jira|jira-cloud|linear)-(.+)$/.exec(token);
    if (prefixed?.[1] && prefixed[2]) {
      const provider = prefixed[1] === 'linear' ? 'linear' : 'jira_cloud';
      const tail = prefixed[2];
      const state = SINGLE_STATES[tail];
      if (state !== undefined) {
        states[provider] = state;
        if (state !== 'active') filing[provider] = false;
      } else if (FILING_TOKEN.test(token) && FILING_TRUE[tail] !== undefined) {
        filing[provider] = true;
      } else if (FILING_TOKEN.test(token) && FILING_FALSE[tail] !== undefined) {
        filing[provider] = false;
      }
      continue;
    }
    const state = SINGLE_STATES[token];
    if (state) {
      states.jira_cloud = state;
      states.linear = state;
      if (state !== 'active') {
        filing.jira_cloud = false;
        filing.linear = false;
      }
    }
  }
  return { states, filing, reader, loading };
}

/** The scopes a connection holds once write consent was granted. */
export const JIRA_WRITE_SCOPES: readonly string[] = [
  'read:jira-work',
  'write:jira-work',
  'read:jira-user',
  'offline_access',
];

export const LINEAR_WRITE_SCOPES: readonly string[] = ['read', 'write'];

export function writeScopesFor(provider: TrackerProviderKey): readonly string[] {
  return provider === 'jira_cloud' ? JIRA_WRITE_SCOPES : LINEAR_WRITE_SCOPES;
}

export function connectionFor(
  provider: TrackerProviderKey,
  state: ProviderState,
  mayFile = false,
): TrackerConnectionDto | null {
  if (state === 'none' || state === 'pending') return null;
  const filing = mayFile && state === 'active';
  return {
    id: PROVIDER_IDS[provider],
    provider,
    state,
    capabilities: { create_issue: filing },
    granted_scopes: [
      ...(filing
        ? writeScopesFor(provider)
        : provider === 'jira_cloud'
          ? JIRA_SCOPES
          : LINEAR_SCOPES),
    ],
    created_at: '2026-12-01T08:00:00.000Z',
  };
}

export function freshSlot(
  provider: TrackerProviderKey,
  state: ProviderState,
  mayFile = false,
): ProviderSlot {
  const connection = connectionFor(provider, state, mayFile);
  return {
    connection,
    pending: false,
    pendingWrite: false,
    sync: connection?.state === 'active' ? seededSyncStatus() : neverSynced(),
    boundResource: null,
    importedKeys: new Set(),
    stoppedAt: null,
  };
}

export function liveConnection(slot: ProviderSlot): TrackerConnectionDto | null {
  const connection = slot.connection;
  return connection === null || connection.state === 'disconnected' ? null : connection;
}

export function requestIdOf(request: { headers: { get(name: string): string | null } }): string {
  return request.headers.get('X-Request-Id') ?? newUuid();
}

export function successEntry(
  operation: string,
  body: unknown,
  request: { headers: { get(name: string): string | null } },
  options: { status?: number; latency?: number; headers?: Record<string, string> } = {},
): FixtureEntry {
  return answer(operation, body, {
    ...(options.status === undefined ? {} : { status: options.status }),
    ...(options.latency === undefined ? {} : { latency: options.latency }),
    headers: { 'X-Request-Id': requestIdOf(request), ...(options.headers ?? {}) },
  });
}

export function failureEntry(
  operation: string,
  request: { headers: { get(name: string): string | null } },
  status: number,
  code: string,
  details: readonly ErrorEnvelopeDetail[] = [],
  headers: Record<string, string> = {},
  retryable = false,
): FixtureEntry {
  const requestId = requestIdOf(request);
  return answer(
    operation,
    {
      error: {
        code,
        message: 'The tracker fixture request was refused.',
        request_id: requestId,
        retryable,
        ...(details.length === 0 ? {} : { details }),
      },
    },
    { status, headers: { 'X-Request-Id': requestId, ...headers } },
  );
}

/** The 422 body whose `details[].reason` is the pointer the page reads (selection, filter, offer). */
export function invalidEntry(
  operation: string,
  request: { headers: { get(name: string): string | null } },
  path: string,
  reason: string,
): FixtureEntry {
  return failureEntry(operation, request, 422, 'request_invalid', [{ path, reason }]);
}

/** Refusals shared by every tracker operation, keyed by the variant token. */
/**
 * The shared per-token refusals, read by every tracker operation. `withConflict` adds the
 * generic 409 tokens (connection-exists, provider-unavailable, reauth-required).
 */
export function tokenRefusal(
  operation: string,
  variant: string,
  request: { headers: { get(name: string): string | null } },
  withConflict: boolean,
): FixtureEntry | undefined {
  for (const token of variant.split(',')) {
    const refusal = sharedRefusal(operation, token, request);
    if (refusal !== undefined) return refusal;
    if (withConflict) {
      const conflict = conflictRefusal(operation, token, request);
      if (conflict !== undefined) return conflict;
    }
  }
  return undefined;
}

export function sharedRefusal(
  operation: string,
  variant: string,
  request: { headers: { get(name: string): string | null } },
): FixtureEntry | undefined {
  switch (variant.replace(/_/g, '-')) {
    case 'forbidden':
      return failureEntry(operation, request, 403, 'forbidden');
    case 'unauthorized':
    case 'unauthenticated':
      return failureEntry(operation, request, 401, 'unauthenticated');
    case 'not-found':
      return failureEntry(operation, request, 404, 'not_found');
    case 'rate-limited':
      return failureEntry(
        operation,
        request,
        429,
        'rate_limited',
        [],
        { 'Retry-After': '3' },
        true,
      );
    case 'unavailable':
      return failureEntry(operation, request, 503, 'unavailable', [], { 'Retry-After': '2' }, true);
    case 'payload-too-large':
      return failureEntry(operation, request, 413, 'payload_too_large');
    default:
      return undefined;
  }
}

/** Operation-specific 409 refusals (authorize, resources, sync). */
export function conflictRefusal(
  operation: string,
  variant: string,
  request: { headers: { get(name: string): string | null } },
): FixtureEntry | undefined {
  switch (variant.replace(/_/g, '-')) {
    case 'connection-exists':
      return failureEntry(operation, request, 409, 'tracker_connection_exists');
    case 'provider-unavailable':
      return failureEntry(operation, request, 409, 'tracker_provider_unavailable');
    case 'reauth-required':
      return failureEntry(operation, request, 409, 'tracker_reauth_required');
    default:
      return undefined;
  }
}
