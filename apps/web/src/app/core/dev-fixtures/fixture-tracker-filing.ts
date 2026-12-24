// Stateful fake of the tracker filing routes: previewTrackerIssue, createTrackerIssue,
// getTrackerIssue and the issue-URL lookup through listTrackerBugs. Every state the contract
// names is selected through `fixture.variant.<operation>`; a source is resolved against the
// manual-run state and the seeded attempt corpus, so unknown ids are never answered.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type {
  TrackerIssueCreateResponse,
  TrackerIssueOperationDto,
  TrackerIssueSourceDto,
} from '@evidgate/sdk';
import type { FixtureEntry } from './fixture-catalog';
import { objectBody } from './fixture-requirements';
import { queryParameter } from './fixture-routes';
import { contentVariantOf, filingContentHash, filingPreview } from './fixture-filing-content';
import {
  resolveFilingSource,
  sourceKeyOf,
  type FilingSourceDeps,
  type SourceResolution,
} from './fixture-filing-facts';
import {
  COMMON_ERRORS,
  CREATE_MODES,
  FilingStore,
  REFUSAL_REASONS,
  type ErrorShape,
  type FilingRecord,
  type FilingState,
} from './fixture-filing-state';
import {
  failureEntry,
  slotOfConnection,
  successEntry,
  tokenRefusal,
  type ProjectTrackers,
  type TrackerProviderKey,
} from './fixture-tracker-state';

type VariantFor = (operation: string) => string;
type StoreOf = (project: string, variantFor: VariantFor) => ProjectTrackers;

export interface FilingFixtureDeps {
  readonly storeOf: StoreOf;
  readonly sources: FilingSourceDeps;
}

const PREVIEW = /^\/projects\/([^/]+)\/tracker\/issues\/preview$/;
const ISSUES = /^\/projects\/([^/]+)\/tracker\/issues$/;
const ONE = /^\/projects\/([^/]+)\/tracker\/issues\/([^/]+)$/;
const BUGS = /^\/projects\/([^/]+)\/tracker-bugs$/;

function normalize(variant: string): string {
  return variant.trim().replace(/_/g, '-').toLowerCase();
}

function stringOf(value: unknown): string | null {
  return typeof value === 'string' && value !== '' ? value : null;
}

function parseSource(raw: unknown): TrackerIssueSourceDto | null {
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

function forcedError(
  operation: string,
  variant: string,
  request: HttpRequest<unknown>,
): FixtureEntry | undefined {
  const refusal = tokenRefusal(operation, variant, request, true);
  if (refusal !== undefined) return refusal;
  const shape = COMMON_ERRORS[variant];
  return shape === undefined ? undefined : errorEntry(operation, request, shape);
}

function sourceFailure(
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

function badBody(operation: string, request: HttpRequest<unknown>, path: string): FixtureEntry {
  return failureEntry(operation, request, 422, 'request_invalid', [
    { path, reason: 'invalid_type' },
  ]);
}

function dtoOf(record: FilingRecord, state: FilingState): TrackerIssueOperationDto {
  return {
    id: record.id,
    connection_id: record.connectionId,
    state,
    refusal_reason: record.refusalReason,
    issue_key: record.issueKey,
    tracker_item_id: record.trackerItemId,
    reserved_at: record.reservedAt,
  };
}

function createAnswer(record: FilingRecord, alreadyFiled: boolean): TrackerIssueCreateResponse {
  return { ...dtoOf(record, record.state), already_filed: alreadyFiled };
}

function refusalReasonOf(variant: string): string | null {
  if (variant === 'refused') return 'provider_refused';
  if (!variant.startsWith('refused-')) return null;
  return REFUSAL_REASONS[variant.slice('refused-'.length)] ?? null;
}

/** The state and settlement a create variant starts the new record in. */
function initialRecordState(variant: string): {
  state: FilingState;
  settleTo: FilingState | null;
  settleReadsLeft: number;
  readExpired: boolean;
  issues: boolean;
  item: boolean;
} {
  const refusal = refusalReasonOf(variant);
  const mode = refusal !== null ? 'refused' : (CREATE_MODES[variant] ?? 'created');
  switch (mode) {
    case 'refused':
      return {
        state: 'refused',
        settleTo: null,
        settleReadsLeft: 0,
        readExpired: false,
        issues: false,
        item: false,
      };
    case 'reserved':
      return {
        state: 'reserved',
        settleTo: 'created',
        settleReadsLeft: 2,
        readExpired: false,
        issues: false,
        item: false,
      };
    case 'reserved_stuck':
      return {
        state: 'reserved',
        settleTo: null,
        settleReadsLeft: 0,
        readExpired: false,
        issues: false,
        item: false,
      };
    case 'reserved_expired':
      return {
        state: 'reserved',
        settleTo: null,
        settleReadsLeft: 0,
        readExpired: true,
        issues: false,
        item: false,
      };
    case 'unknown':
      return {
        state: 'unknown',
        settleTo: 'created',
        settleReadsLeft: 0,
        readExpired: false,
        issues: false,
        item: false,
      };
    case 'unknown_stuck':
      return {
        state: 'unknown',
        settleTo: null,
        settleReadsLeft: 0,
        readExpired: false,
        issues: false,
        item: false,
      };
    case 'link_failed':
      return {
        state: 'link_failed',
        settleTo: 'linked',
        settleReadsLeft: 0,
        readExpired: false,
        issues: true,
        item: false,
      };
    case 'linked':
      return {
        state: 'linked',
        settleTo: null,
        settleReadsLeft: 0,
        readExpired: false,
        issues: true,
        item: true,
      };
    default:
      return {
        state: 'created',
        settleTo: null,
        settleReadsLeft: 0,
        readExpired: false,
        issues: true,
        item: true,
      };
  }
}

/** The filing routes of one tracker fixture scenario, with its per-project operation records. */
export class TrackerFilingFixture {
  private readonly stores = new Map<string, FilingStore>();

  constructor(private readonly deps: FilingFixtureDeps) {}

  entry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const preview = PREVIEW.exec(path);
    if (preview?.[1] && request.method === 'POST') {
      return this.preview(request, preview[1], variantFor);
    }
    const issues = ISSUES.exec(path);
    if (issues?.[1] && request.method === 'POST') {
      return this.create(request, issues[1], variantFor);
    }
    const one = ONE.exec(path);
    if (one?.[1] && one[2] && request.method === 'GET') {
      return this.read(request, one[1], one[2], variantFor);
    }
    const bugs = BUGS.exec(path);
    if (bugs?.[1] && request.method === 'GET') {
      return this.bugs(request, bugs[1], variantFor);
    }
    return undefined;
  }

  private filingStore(project: string): FilingStore {
    const existing = this.stores.get(project);
    if (existing !== undefined) return existing;
    const fresh = new FilingStore();
    this.stores.set(project, fresh);
    return fresh;
  }

  private preview(
    request: HttpRequest<unknown>,
    project: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const operation = 'previewTrackerIssue';
    const variant = normalize(variantFor(operation));
    const early = forcedError(operation, variant, request);
    if (early !== undefined) return early;
    const body = objectBody(request);
    const connectionId = stringOf(body['connection_id']);
    const source = parseSource(body['source']);
    if (connectionId === null) return badBody(operation, request, '/connection_id');
    if (source === null) return badBody(operation, request, '/source');
    const store = this.deps.storeOf(project, variantFor);
    if (store.reader) return failureEntry(operation, request, 403, 'forbidden');
    const found = slotOfConnection(store, connectionId);
    const connection = found?.slot.connection ?? null;
    if (found === null || connection === null || connection.state === 'disconnected') {
      return failureEntry(operation, request, 404, 'not_found');
    }
    if (connection.state === 'needs_reauth') {
      return failureEntry(operation, request, 409, 'tracker_reauth_required');
    }
    if (connection.capabilities.create_issue !== true) {
      return failureEntry(operation, request, 409, 'tracker_write_disabled');
    }
    const resolved = resolveFilingSource(source, this.deps.sources);
    if (!resolved.ok) return sourceFailure(operation, request, resolved);
    const filer = this.filingStore(project);
    const preview = filingPreview(
      found.provider,
      resolved.facts,
      project,
      contentVariantOf(variant),
      filer.revisionOf(resolved.sourceKey),
    );
    return successEntry(operation, preview, request);
  }

  private create(
    request: HttpRequest<unknown>,
    project: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const operation = 'createTrackerIssue';
    const variant = normalize(variantFor(operation));
    const early = forcedError(operation, variant, request);
    if (early !== undefined) return early;
    const idempotencyKey = request.headers.get('Idempotency-Key');
    if (idempotencyKey === null || idempotencyKey.trim() === '' || idempotencyKey.length > 128) {
      return failureEntry(operation, request, 400, 'request_invalid');
    }
    const body = objectBody(request);
    const connectionId = stringOf(body['connection_id']);
    const source = parseSource(body['source']);
    const contentHash = stringOf(body['content_hash']);
    if (connectionId === null) return badBody(operation, request, '/connection_id');
    if (source === null) return badBody(operation, request, '/source');
    if (contentHash === null) return badBody(operation, request, '/content_hash');
    const sourceKey = sourceKeyOf(source);
    if (sourceKey === null) return badBody(operation, request, '/source');
    const store = this.deps.storeOf(project, variantFor);
    if (store.reader) return failureEntry(operation, request, 403, 'forbidden');
    const filer = this.filingStore(project);
    const replay = this.replay(
      request,
      operation,
      variant,
      filer,
      idempotencyKey,
      connectionId,
      sourceKey,
      contentHash,
    );
    if (replay !== undefined) return replay;
    const found = slotOfConnection(store, connectionId);
    const connection = found?.slot.connection ?? null;
    if (found === null || connection === null || connection.state === 'disconnected') {
      return failureEntry(operation, request, 404, 'not_found');
    }
    if (connection.state === 'needs_reauth') {
      return failureEntry(operation, request, 409, 'tracker_reauth_required');
    }
    if (connection.capabilities.create_issue !== true) {
      return failureEntry(operation, request, 409, 'tracker_write_disabled');
    }
    const resolved = resolveFilingSource(source, this.deps.sources);
    if (!resolved.ok) return sourceFailure(operation, request, resolved);
    if (variant === 'preview-changed-once' && filer.changedOnceCount(resolved.sourceKey) === 0) {
      filer.markChangedOnce(resolved.sourceKey);
      filer.bumpRevision(resolved.sourceKey);
      return failureEntry(operation, request, 409, 'tracker_preview_changed');
    }
    const content = contentVariantOf(variantFor('previewTrackerIssue'));
    const expected = filingContentHash(
      resolved.facts,
      content,
      filer.revisionOf(resolved.sourceKey),
    );
    if (contentHash !== expected) {
      return failureEntry(operation, request, 409, 'tracker_preview_changed');
    }
    const existing = filer.activeFor(connectionId, resolved.sourceKey);
    if (existing !== undefined) {
      filer.reconcile(existing);
      return variant === 'lost-always'
        ? successEntry(operation, undefined, request, { status: 0 })
        : successEntry(operation, createAnswer(existing, true), request);
    }
    const record = this.reserve(filer, variant, {
      project,
      connectionId,
      provider: found.provider,
      sourceKey: resolved.sourceKey,
      title: resolved.facts.title,
      bodyHash: contentHash,
      idempotencyKey,
    });
    if (variant === 'lost' || variant === 'lost-always') {
      return successEntry(operation, undefined, request, { status: 0 });
    }
    const alreadyFiled = record.state === 'refused' ? false : record.alreadyFiledOnCreate;
    return successEntry(operation, createAnswer(record, alreadyFiled), request);
  }

  /** Answers a repeated Idempotency-Key: the stored filing, settled as a repeated create does. */
  private replay(
    request: HttpRequest<unknown>,
    operation: string,
    variant: string,
    filer: FilingStore,
    idempotencyKey: string,
    connectionId: string,
    sourceKey: string,
    contentHash: string,
  ): FixtureEntry | undefined {
    const prior = filer.byIdempotencyKey(idempotencyKey);
    if (prior === undefined) return undefined;
    if (prior.connectionId !== connectionId || prior.sourceKey !== sourceKey) {
      return failureEntry(operation, request, 409, 'idempotency_conflict');
    }
    if (variant === 'lost-always') {
      return successEntry(operation, undefined, request, { status: 0 });
    }
    filer.reconcile(prior);
    if (prior.bodyHash !== contentHash && prior.state !== 'refused') {
      return failureEntry(operation, request, 409, 'idempotency_conflict');
    }
    return successEntry(operation, createAnswer(prior, prior.state !== 'refused'), request);
  }

  private reserve(
    filer: FilingStore,
    variant: string,
    base: {
      project: string;
      connectionId: string;
      provider: TrackerProviderKey;
      sourceKey: string;
      title: string;
      bodyHash: string;
      idempotencyKey: string;
    },
  ): FilingRecord {
    const reason = refusalReasonOf(variant);
    const shape = initialRecordState(variant);
    const issued = shape.issues ? filer.nextIssueKey(base.provider) : null;
    return filer.add({
      project: base.project,
      connectionId: base.connectionId,
      provider: base.provider,
      sourceKey: base.sourceKey,
      title: base.title,
      bodyHash: base.bodyHash,
      idempotencyKey: base.idempotencyKey,
      state: shape.state,
      refusalReason: reason,
      issueKey: issued?.key ?? null,
      trackerItemId: issued !== null && shape.item ? issued.itemId : null,
      settleTo: shape.settleTo,
      settleReadsLeft: shape.settleReadsLeft,
      readExpired: shape.readExpired,
      alreadyFiledOnCreate: CREATE_MODES[variant] === 'already_filed',
    });
  }

  private read(
    request: HttpRequest<unknown>,
    project: string,
    operationId: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const operation = 'getTrackerIssue';
    const variant = normalize(variantFor(operation));
    const early = forcedError(operation, variant, request);
    if (early !== undefined) return early;
    const store = this.deps.storeOf(project, variantFor);
    if (store.reader) return failureEntry(operation, request, 403, 'forbidden');
    const filer = this.filingStore(project);
    const record = filer.byOperationId(operationId);
    if (record === undefined) return undefined;
    if (variant === 'expired' && record.state === 'reserved') {
      return successEntry(operation, dtoOf(record, 'unknown'), request);
    }
    const state = filer.read(record);
    return successEntry(operation, dtoOf(record, state), request);
  }

  private bugs(
    request: HttpRequest<unknown>,
    project: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const operation = 'listTrackerBugs';
    if (normalize(variantFor(operation)) !== 'ok') return undefined;
    const q = queryParameter(request.urlWithParams, 'q');
    if (q === null || q === '') return undefined;
    const record = this.filingStore(project).records.find(
      (row) =>
        row.issueKey === q &&
        row.trackerItemId !== null &&
        (row.state === 'created' || row.state === 'linked'),
    );
    if (record === undefined || record.issueKey === null || record.trackerItemId === null) {
      return undefined;
    }
    const url =
      record.provider === 'linear' ? `https://linear.app/evidgate/issue/${record.issueKey}` : null;
    return successEntry(
      operation,
      {
        items: [
          {
            tracker_item_id: record.trackerItemId,
            provider: record.provider,
            key: record.issueKey,
            title: record.title,
            url,
            is_open: true,
          },
        ],
        next_cursor: null,
      },
      request,
    );
  }
}
