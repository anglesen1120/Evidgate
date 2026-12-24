// Stateful fake of the tracker-connection routes: per-provider connection state (not connected,
// active, needs_reauth, disconnected), the reader-without-write refusal, resources, a two-page
// preview, an import that completes or stops early with a resumable cursor, and a sync that moves
// from queued to running to a finished outcome. Variants come from `FixtureToggles` per operation.
import type { HttpRequest } from '@angular/common/http';
import type {
  TrackerConnectionDto,
  TrackerImportPreviewResponse,
  TrackerImportResponse,
} from '@evidgate/sdk';
import { newUuid } from '../http/random-id';
import type { FixtureEntry } from './fixture-catalog';
import { objectBody } from './fixture-requirements';
import { seedInstant } from './fixture-requirement-seed';
import { JIRA_RESOURCES, LINEAR_RESOURCES, PAGE_SIZE, SEED_ISSUES } from './fixture-tracker-seed';
import {
  connectionFor,
  conflictRefusal,
  failureEntry,
  freshSlot,
  invalidEntry,
  liveConnection,
  parseConnectionsVariant,
  PROVIDERS,
  sharedRefusal,
  slotOfConnection,
  successEntry,
  type ProjectTrackers,
  type ProviderSlot,
  type TrackerProviderKey,
} from './fixture-tracker-state';
import {
  bodyFailure,
  bodyRefusal,
  cursorIndex,
  validateImportBody,
} from './fixture-tracker-validation';
import { advanceSync } from './fixture-tracker-sync';
import { TrackerFilingFixture } from './fixture-tracker-filing';
import { handleAuthorizeWrite, handleWithdrawWrite } from './fixture-tracker-write';
import type { ManualResultFacts } from './fixture-manual-run-facts';

type VariantFor = (operation: string) => string;

const COLLECTION = /^\/projects\/([^/]+)\/tracker-connections$/;
const AUTHORIZE = /^\/projects\/([^/]+)\/tracker-connections\/([^/]+)\/authorize$/;
const RESOURCES = /^\/projects\/([^/]+)\/tracker-connections\/([^/]+)\/resources$/;
const PREVIEW = /^\/projects\/([^/]+)\/tracker-connections\/([^/]+)\/import-preview$/;
const IMPORT = /^\/projects\/([^/]+)\/tracker-connections\/([^/]+)\/import$/;
const SYNC = /^\/projects\/([^/]+)\/tracker-connections\/([^/]+)\/sync$/;
const ONE = /^\/projects\/([^/]+)\/tracker-connections\/([^/]+)$/;
const WRITE_CONSENT = /^\/projects\/([^/]+)\/tracker-connections\/([^/]+)\/write-consent$/;

const STOP_VARIANTS: Readonly<Record<string, NonNullable<TrackerImportResponse['stop_reason']>>> = {
  partial: 'item_cap',
  'item-cap': 'item_cap',
  throttled: 'throttled',
  deadline: 'deadline',
  'stop-unavailable': 'unavailable',
  'stop-unauthorized': 'unauthorized',
  'parent-overflow': 'parent_overflow',
};

function providerOf(raw: string): TrackerProviderKey | null {
  return PROVIDERS.find((provider) => provider === raw) ?? null;
}

function offeredFor(provider: TrackerProviderKey) {
  return provider === 'jira_cloud' ? JIRA_RESOURCES : LINEAR_RESOURCES;
}

function normalize(variant: string): string {
  return variant.trim().replace(/_/g, '-');
}

export class TrackerFixtureScenario {
  private readonly projects = new Map<string, ProjectTrackers>();
  private readonly filing = new TrackerFilingFixture({
    storeOf: (project, variantFor) => this.store(project, variantFor),
    sources: { manualResult: (id) => this.manualResult(id) },
  });

  constructor(
    private readonly manualResult: (id: string) => ManualResultFacts | null = () => null,
  ) {}

  entry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const authorize = AUTHORIZE.exec(path);
    if (authorize?.[1] && authorize[2] && request.method === 'POST') {
      return this.authorize(request, authorize[1], authorize[2], variantFor);
    }
    const resources = RESOURCES.exec(path);
    if (resources?.[1] && resources[2] && request.method === 'GET') {
      return this.resources(request, resources[1], resources[2], variantFor);
    }
    const preview = PREVIEW.exec(path);
    if (preview?.[1] && preview[2] && request.method === 'POST') {
      return this.preview(request, preview[1], preview[2], variantFor);
    }
    const importing = IMPORT.exec(path);
    if (importing?.[1] && importing[2] && request.method === 'POST') {
      return this.importIssues(request, importing[1], importing[2], variantFor);
    }
    const sync = SYNC.exec(path);
    if (sync?.[1] && sync[2]) {
      if (request.method === 'GET') return this.syncStatus(request, sync[1], sync[2], variantFor);
      if (request.method === 'POST') return this.requestSync(request, sync[1], sync[2], variantFor);
    }
    const one = ONE.exec(path);
    if (one?.[1] && one[2] && request.method === 'DELETE') {
      return this.disconnect(request, one[1], one[2], variantFor);
    }
    const write = WRITE_CONSENT.exec(path);
    if (write?.[1] && write[2]) {
      const storeOf = (project: string, variants: VariantFor) => this.store(project, variants);
      if (request.method === 'POST') {
        return handleAuthorizeWrite(request, write[1], write[2], variantFor, storeOf);
      }
      if (request.method === 'DELETE') {
        return handleWithdrawWrite(request, write[1], write[2], variantFor, storeOf);
      }
    }
    const collection = COLLECTION.exec(path);
    if (collection?.[1] && request.method === 'GET') {
      return this.list(request, collection[1], variantFor);
    }
    return this.filing.entry(request, path, variantFor);
  }

  /** The project's state, reseeded when the list variant changed; writes live inside it. */
  private store(project: string, variantFor: VariantFor): ProjectTrackers {
    const variant = variantFor('listTrackerConnections');
    const existing = this.projects.get(project);
    if (existing && existing.variant === variant) return existing;
    const parsed = parseConnectionsVariant(variant);
    const fresh: ProjectTrackers = {
      variant,
      reader: parsed.reader,
      filing: parsed.filing,
      slots: {
        jira_cloud: freshSlot('jira_cloud', parsed.states.jira_cloud, parsed.filing.jira_cloud),
        linear: freshSlot('linear', parsed.states.linear, parsed.filing.linear),
      },
    };
    this.projects.set(project, fresh);
    return fresh;
  }

  private refusalFor(
    operation: string,
    variant: string,
    request: HttpRequest<unknown>,
    withConflict = false,
  ): FixtureEntry | undefined {
    for (const token of variant.split(',')) {
      const shared = sharedRefusal(operation, token, request);
      if (shared) return shared;
      const conflict = withConflict ? conflictRefusal(operation, token, request) : undefined;
      if (conflict) return conflict;
    }
    return undefined;
  }

  private list(
    request: HttpRequest<unknown>,
    project: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const operation = 'listTrackerConnections';
    const variant = variantFor(operation);
    const refusal = this.refusalFor(operation, variant, request);
    if (refusal) return refusal;
    const store = this.store(project, variantFor);
    for (const provider of PROVIDERS) {
      const slot = store.slots[provider];
      if (slot.pending) {
        slot.pending = false;
        slot.connection = connectionFor(provider, 'active');
      }
      if (slot.pendingWrite) {
        slot.pendingWrite = false;
        slot.connection = connectionFor(provider, 'active', store.filing[provider]);
      }
    }
    const items = PROVIDERS.map((provider) => store.slots[provider].connection).filter(
      (connection): connection is TrackerConnectionDto => connection !== null,
    );
    const loading = parseConnectionsVariant(variant).loading;
    return successEntry(operation, { items }, request, { latency: loading ? 60_000 : 0 });
  }

  private authorize(
    request: HttpRequest<unknown>,
    project: string,
    rawProvider: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const operation = 'authorizeTrackerConnection';
    const provider = providerOf(rawProvider);
    if (provider === null) return failureEntry(operation, request, 404, 'not_found');
    const variant = variantFor(operation);
    const refusal = this.refusalFor(operation, variant, request, true);
    if (refusal) return refusal;
    const store = this.store(project, variantFor);
    if (store.reader) return failureEntry(operation, request, 403, 'forbidden');
    const slot = store.slots[provider];
    if (slot.connection?.state === 'active') {
      return failureEntry(operation, request, 409, 'tracker_connection_exists');
    }
    const cancelled = normalize(variant) === 'cancelled' || normalize(variant) === 'denied';
    if (!cancelled) slot.pending = true;
    const redirect = `${location.origin}/v1/tracker-connections/${provider}/callback`;
    const state = newUuid();
    const authorizationUrl =
      provider === 'jira_cloud'
        ? `https://auth.atlassian.com/authorize?audience=api.atlassian.com&client_id=evidgate-fixture` +
          `&scope=read%3Ajira-work%20read%3Ajira-user%20offline_access&redirect_uri=${encodeURIComponent(redirect)}` +
          `&state=${state}&response_type=code&prompt=consent`
        : `https://linear.app/oauth/authorize?client_id=evidgate-fixture&redirect_uri=${encodeURIComponent(redirect)}` +
          `&response_type=code&scope=read&state=${state}`;
    return successEntry(
      operation,
      {
        authorization_url: authorizationUrl,
        expires_at: new Date(Date.now() + 600_000).toISOString(),
      },
      request,
    );
  }

  private disconnect(
    request: HttpRequest<unknown>,
    project: string,
    connectionId: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const operation = 'disconnectTrackerConnection';
    const variant = variantFor(operation);
    const refusal = this.refusalFor(operation, variant, request, true);
    if (refusal) return refusal;
    const store = this.store(project, variantFor);
    if (store.reader) return failureEntry(operation, request, 403, 'forbidden');
    const found = slotOfConnection(store, connectionId);
    if (found === null || liveConnection(found.slot) === null) {
      return failureEntry(operation, request, 404, 'not_found');
    }
    const connection = found.slot.connection;
    if (connection !== null) found.slot.connection = { ...connection, state: 'disconnected' };
    found.slot.pending = false;
    found.slot.sync = {
      state: 'idle',
      trigger: null,
      next_sync_at: null,
      last_finished_at: null,
      last_completed_at: null,
      last_outcome: null,
      last_reason: null,
      last_counts: {
        read: 0,
        created: 0,
        updated: 0,
        unchanged: 0,
        items_only: 0,
        skipped: 0,
        removed: 0,
      },
    };
    return successEntry(operation, undefined, request, { status: 204 });
  }

  private resources(
    request: HttpRequest<unknown>,
    project: string,
    connectionId: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const operation = 'listTrackerImportResources';
    const variant = variantFor(operation);
    const refusal = this.refusalFor(operation, variant, request, true);
    if (refusal) return refusal;
    const store = this.store(project, variantFor);
    if (store.reader) return failureEntry(operation, request, 403, 'forbidden');
    const found = slotOfConnection(store, connectionId);
    if (found === null || liveConnection(found.slot) === null) {
      return failureEntry(operation, request, 404, 'not_found');
    }
    if (found.slot.connection?.state === 'needs_reauth') {
      return failureEntry(operation, request, 409, 'tracker_reauth_required');
    }
    if (normalize(variant) === 'empty') return successEntry(operation, { resources: [] }, request);
    return successEntry(operation, { resources: offeredFor(found.provider) }, request);
  }

  private preview(
    request: HttpRequest<unknown>,
    project: string,
    connectionId: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const operation = 'previewTrackerImport';
    const variant = normalize(variantFor(operation));
    const refusal =
      this.refusalFor(operation, variant, request, true) ??
      bodyRefusal(operation, variant, request);
    if (refusal) return refusal;
    const store = this.store(project, variantFor);
    if (store.reader) return failureEntry(operation, request, 403, 'forbidden');
    const found = slotOfConnection(store, connectionId);
    const connection = found?.slot.connection ?? null;
    if (found === null || connection === null || connection.state === 'disconnected') {
      return failureEntry(operation, request, 404, 'not_found');
    }
    if (connection.state === 'needs_reauth') {
      return failureEntry(operation, request, 409, 'tracker_reauth_required');
    }
    const body = validateImportBody(
      connection,
      offeredFor(found.provider).map((resource) => resource.id),
      objectBody(request),
      found.slot.boundResource,
    );
    if (!body.ok) return bodyFailure(operation, request, body.status, body.details);
    if (variant === 'empty') {
      const empty: TrackerImportPreviewResponse = { items: [], next_cursor: null };
      return successEntry(operation, empty, request);
    }
    const start =
      variant === 'single-page' ? 0 : cursorIndex(body.value.cursor, SEED_ISSUES.length);
    if (start < 0) return invalidEntry(operation, request, 'cursor', 'invalid_cursor');
    const end = variant === 'single-page' ? SEED_ISSUES.length : start + PAGE_SIZE;
    const items = SEED_ISSUES.slice(start, end);
    const next = end < SEED_ISSUES.length ? `preview:${end}` : null;
    const page: TrackerImportPreviewResponse = { items, next_cursor: next };
    return successEntry(operation, page, request);
  }

  private importIssues(
    request: HttpRequest<unknown>,
    project: string,
    connectionId: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const operation = 'importTrackerIssues';
    const variant = normalize(variantFor(operation));
    const refusal =
      this.refusalFor(operation, variant, request, true) ??
      bodyRefusal(operation, variant, request);
    if (refusal) return refusal;
    const store = this.store(project, variantFor);
    if (store.reader) return failureEntry(operation, request, 403, 'forbidden');
    const found = slotOfConnection(store, connectionId);
    const connection = found?.slot.connection ?? null;
    if (found === null || connection === null || connection.state === 'disconnected') {
      return failureEntry(operation, request, 404, 'not_found');
    }
    if (connection.state === 'needs_reauth') {
      return failureEntry(operation, request, 409, 'tracker_reauth_required');
    }
    const body = validateImportBody(
      connection,
      offeredFor(found.provider).map((resource) => resource.id),
      objectBody(request),
      found.slot.boundResource,
    );
    if (!body.ok) return bodyFailure(operation, request, body.status, body.details);
    const starting =
      body.value.cursor === null ? 0 : cursorIndex(body.value.cursor, SEED_ISSUES.length);
    if (starting < 0) return invalidEntry(operation, request, 'cursor', 'invalid_cursor');
    const stop = starting === 0 ? STOP_VARIANTS[variant] : undefined;
    const end =
      variant === 'empty' ? 0 : stop === undefined ? SEED_ISSUES.length : starting + PAGE_SIZE;
    const page = variant === 'empty' ? [] : SEED_ISSUES.slice(starting, end);
    const result = this.applyImport(found.slot, page, optionsFor(stop ?? null, end));
    if (stop === undefined) {
      found.slot.boundResource = body.value.resourceId;
      found.slot.stoppedAt = null;
      if (found.slot.sync.next_sync_at === null) {
        found.slot.sync = { ...found.slot.sync, next_sync_at: seedInstant(24 * 60) };
      }
    } else {
      found.slot.stoppedAt = variant === 'parent-overflow' ? null : end;
    }
    return successEntry(operation, result, request);
  }

  private applyImport(
    slot: ProviderSlot,
    page: readonly (typeof SEED_ISSUES)[number][],
    stop: { reason: TrackerImportResponse['stop_reason']; resume: number | null },
  ): TrackerImportResponse {
    let created = 0;
    let unchanged = 0;
    let trackerItems = 0;
    for (const item of page) {
      if (slot.importedKeys.has(item.key)) {
        unchanged += 1;
        continue;
      }
      slot.importedKeys.add(item.key);
      if (item.becomes === 'requirement') created += 1;
      else trackerItems += 1;
    }
    return {
      issues_read: page.length,
      requirements_created: created,
      requirements_updated: 0,
      issues_unchanged: unchanged,
      tracker_items: trackerItems,
      skipped: 0,
      parents_unresolved: 0,
      partial: stop.reason !== null,
      next_cursor: stop.resume === null ? null : `import:${stop.resume}`,
      stop_reason: stop.reason,
    };
  }

  private syncStatus(
    request: HttpRequest<unknown>,
    project: string,
    connectionId: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const operation = 'getTrackerSyncStatus';
    const variant = normalize(variantFor(operation));
    const refusal = this.refusalFor(operation, variant, request);
    if (refusal) return refusal;
    const store = this.store(project, variantFor);
    const found = slotOfConnection(store, connectionId);
    if (found === null || liveConnection(found.slot) === null) {
      return failureEntry(operation, request, 404, 'not_found');
    }
    const status = advanceSync(found.slot, variant);
    return successEntry(operation, status, request);
  }

  private requestSync(
    request: HttpRequest<unknown>,
    project: string,
    connectionId: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const operation = 'requestTrackerSync';
    const variant = normalize(variantFor(operation));
    const refusal = this.refusalFor(operation, variant, request, true);
    if (refusal) return refusal;
    const store = this.store(project, variantFor);
    if (store.reader) return failureEntry(operation, request, 403, 'forbidden');
    const found = slotOfConnection(store, connectionId);
    if (found === null || liveConnection(found.slot) === null) {
      return failureEntry(operation, request, 404, 'not_found');
    }
    const { slot } = found;
    if (slot.connection?.state === 'needs_reauth') {
      return failureEntry(operation, request, 409, 'tracker_reauth_required');
    }
    const hasSelection = slot.boundResource !== null || slot.sync.last_completed_at !== null;
    if (variant === 'selection-required' || !hasSelection) {
      return invalidEntry(operation, request, '/selection', 'selection_required');
    }
    const busy = slot.sync.state === 'queued' || slot.sync.state === 'running';
    const throttled =
      slot.sync.last_reason === 'throttled' &&
      slot.sync.next_sync_at !== null &&
      slot.sync.next_sync_at > seedInstant(0);
    if (!busy && !throttled) slot.sync = { ...slot.sync, state: 'queued', trigger: 'manual' };
    return successEntry(operation, slot.sync, request, { status: 202 });
  }
}

function optionsFor(
  stop: TrackerImportResponse['stop_reason'],
  end: number,
): { reason: TrackerImportResponse['stop_reason']; resume: number | null } {
  if (stop === null) return { reason: null, resume: null };
  if (stop === 'parent_overflow') return { reason: stop, resume: null };
  return { reason: stop, resume: end };
}
