import type { HttpRequest } from '@angular/common/http';
import type {
  ApplyAuthoringChangesRequest,
  ApplyAuthoringChangesResponse,
  AuthoringChangeListItem,
  AuthoringChangePageResponse,
  AuthoringChangeV1,
} from '@evidgate/sdk';
import initial from '../../../../../../fixtures/web-api/authoring-pending-list/input.json';
import applied from '../../../../../../fixtures/web-api/authoring-pending-apply/input.json';
import { newUuid } from '../http/random-id';
import type { FixtureEntry } from './fixture-catalog-entries';
import { findFixtureEntry } from './fixture-catalog';

const ETAG = '"batch-7"';
/** The one project whose applied history is seeded. */
const HISTORY_PROJECT = '018f0000-0000-7000-8000-000000000011';
export class AuthoringPendingFixtureScenario {
  private readonly queues = new Map<string, readonly AuthoringChangeListItem[]>();
  private readonly receipts = new Map<string, ApplyAuthoringChangesResponse>();
  entry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: (operation: string) => string,
  ): FixtureEntry | undefined {
    const history = /^\/projects\/([^/]+)\/authoring\/versions$/.exec(path);
    if (request.method === 'GET' && history?.[1])
      return this.recentVersions(request, history[1], variantFor);
    const match = /^\/projects\/([^/]+)\/authoring\/changes(:apply)?$/.exec(path);
    if (!match?.[1]) return undefined;
    const project = match[1];
    const rows = this.queues.get(project) ?? (initial.body as AuthoringChangePageResponse).items;
    if (request.method === 'GET' && !match[2] && variantFor('listAuthoringChanges') === 'ok') {
      const params = new URL(request.urlWithParams, 'https://fixture.invalid').searchParams;
      const ids = params.getAll('ids').flatMap((value) => value.split(','));
      if (ids.length)
        return this.answer(
          'listAuthoringChanges',
          {
            items: rows
              .filter((row) => ids.includes(row.change_id))
              .map((row) => ({ ...row, stale: false })),
            next_cursor: null,
          },
          ETAG,
        );
      // The contract narrows the page by the exact `target_id` and by `state`; both are exact,
      // never a prefix or substring match.
      const target = params.get('target_id');
      const state = params.get('state');
      return this.answer('listAuthoringChanges', {
        items: rows.filter(
          (row) => (!target || row.target_id === target) && (!state || row.state === state),
        ),
        next_cursor: null,
      });
    }
    if (request.method !== 'POST') return undefined;
    if (!match[2]) return this.queued(request, project, rows, variantFor);
    const variant = variantFor('applyAuthoringChanges');
    if (variant !== 'ok') return findFixtureEntry('applyAuthoringChanges', variant);
    if (request.headers.get('If-Match') !== ETAG)
      return findFixtureEntry('applyAuthoringChanges', 'stale');
    const body = parsed<ApplyAuthoringChangesRequest>(request);
    if (!Array.isArray(body?.change_ids)) return undefined;
    const key = project + ':' + request.headers.get('Idempotency-Key');
    const replay = this.receipts.get(key);
    if (replay) return this.answer('applyAuthoringChanges', replay);
    const selected = rows.filter((row) => body.change_ids.includes(row.change_id));
    if (selected.length !== body.change_ids.length)
      return findFixtureEntry('applyAuthoringChanges', 'stale');
    const receipt: ApplyAuthoringChangesResponse = {
      ...applied.body,
      applied_change_ids: selected.map((row) => row.change_id),
      versions: selected
        .filter((row) => row.change_type !== 'comment')
        .map((row) => ({
          entity_kind: 'checklist_item',
          entity_id: row.target_id,
          version_no: row.base_version + 1,
        })),
      lineage: selected.flatMap(lineageOf),
    };
    this.receipts.set(key, receipt);
    this.queues.set(
      project,
      rows.filter((row) => !body.change_ids.includes(row.change_id)),
    );
    return this.answer('applyAuthoringChanges', receipt);
  }
  /** The unfiltered history read; filtered reads belong to the editor and the import history. */
  private recentVersions(
    request: HttpRequest<unknown>,
    project: string,
    variantFor: (operation: string) => string,
  ): FixtureEntry | undefined {
    const params = new URL(request.urlWithParams, 'https://fixture.invalid').searchParams;
    if (params.has('source') || params.has('entity_kind')) return undefined;
    // Answered here, not passed on: the corpus fallback would serve the seeded history.
    if (project !== HISTORY_PROJECT)
      return this.answer('listAuthoringVersions', { items: [], next_cursor: null });
    const variant = variantFor('listAuthoringVersions');
    return findFixtureEntry('listAuthoringVersions', variant === 'ok' ? 'recent' : variant);
  }
  /** A queued merge or split joins the queue, so it can be previewed and applied in one walk. */
  private queued(
    request: HttpRequest<unknown>,
    project: string,
    rows: readonly AuthoringChangeListItem[],
    variantFor: (operation: string) => string,
  ): FixtureEntry | undefined {
    if (variantFor('queueAuthoringChange') !== 'ok') return undefined;
    const change = parsed<AuthoringChangeV1>(request);
    if (change?.change_type !== 'merge' && change?.change_type !== 'split') return undefined;
    const row: AuthoringChangeListItem = {
      change_id: newUuid(),
      target_kind: change.target_kind,
      target_id: change.target_id,
      change_type: change.change_type,
      payload: change.payload,
      state: 'pending',
      source: 'manual',
      base_version: 1,
      author_membership_id: change.target_id,
      reason: change.reason ?? null,
      created_at: '2026-11-19T09:30:00Z',
    };
    this.queues.set(project, [...rows, row]);
    return {
      name: 'authoring-pending-queued',
      document: {
        operation_id: 'queueAuthoringChange',
        variant: 'ok',
        status: 201,
        headers: { ETag: '"1"' },
        latency_ms: 0,
        body: {
          change_id: row.change_id,
          state: 'pending',
          base_version: 1,
          created_at: row.created_at,
        },
      },
    };
  }
  private answer(operation: string, body: unknown, etag?: string): FixtureEntry {
    return {
      name: 'authoring-pending-review-state',
      document: {
        operation_id: operation,
        variant: 'ok',
        status: 200,
        headers: etag ? { ETag: etag } : {},
        latency_ms: 0,
        body,
      },
    };
  }
}

function parsed<T>(request: HttpRequest<unknown>): T {
  return (typeof request.body === 'string' ? JSON.parse(request.body) : request.body) as T;
}

/** The lineage a merge or a split records; a split's new item ids are fresh. */
function lineageOf(row: AuthoringChangeListItem): ApplyAuthoringChangesResponse['lineage'] {
  if (row.change_type === 'merge') {
    const survivor = String(row.payload['survivor_item_id']);
    return (row.payload['source_item_ids'] as string[])
      .filter((source) => source !== survivor)
      .map((source) => ({ from_item_id: source, to_item_id: survivor, relation: 'merged_into' }));
  }
  if (row.change_type !== 'split') return [];
  return (row.payload['new_items'] as unknown[]).map(() => ({
    from_item_id: row.target_id,
    to_item_id: newUuid(),
    relation: 'split_from',
  }));
}
