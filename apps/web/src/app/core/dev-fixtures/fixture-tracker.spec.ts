import { TestBed } from '@angular/core/testing';
import { trackerConsentUrl } from '../data/tracker-consent-url';
import {
  knownSyncReason,
  TrackerDataService,
  trackerRefusalOf,
  type TrackerConnectionDto,
  type TrackerRefusalKind,
} from '../data/tracker-data.service';
import { rejectionOf, setupFixtureBackend } from './fixture-backend.test-support';
import { VALIDATOR } from './fixture-contract.support';

const JIRA_ID = '018f0000-0000-7000-8000-0000000013f1';
const LINEAR_ID = '018f0000-0000-7000-8000-0000000013f2';

async function refusalOf(
  promise: Promise<unknown>,
): Promise<{ kind: TrackerRefusalKind; retryAfterSeconds: number | null }> {
  const error = await rejectionOf(promise);
  const refusal = trackerRefusalOf(error);
  if (refusal === null) throw new Error('expected a tracker refusal');
  return refusal;
}

function expectValid(operation: string, body: unknown, status = 200) {
  expect(VALIDATOR.validateResponse(operation, status, body).errors).toEqual([]);
}

describe('tracker fixture scenario', () => {
  afterEach(() => TestBed.resetTestingModule());

  function setup() {
    const harness = setupFixtureBackend();
    return { ...harness, tracker: TestBed.inject(TrackerDataService) };
  }

  it('seeds an active Jira connection by default and selects provider states by variant', async () => {
    const { tracker, toggles } = setup();
    const seeded = await tracker.listConnections('p1');
    expect(seeded.items.map((item) => [item.provider, item.state])).toEqual([
      ['jira_cloud', 'active'],
    ]);
    expectValid('listTrackerConnections', seeded);

    toggles.setVariant('listTrackerConnections', 'jira-needs-reauth,linear-disconnected');
    const mixed = await tracker.listConnections('p1');
    expect(mixed.items.map((item) => [item.provider, item.state])).toEqual([
      ['jira_cloud', 'needs_reauth'],
      ['linear', 'disconnected'],
    ]);

    toggles.setVariant('listTrackerConnections', 'empty');
    expect((await tracker.listConnections('p1')).items).toEqual([]);

    toggles.setVariant('listTrackerConnections', 'linear-active');
    const withLinear = await tracker.listConnections('p1');
    expect(withLinear.items.find((item) => item.provider === 'linear')?.granted_scopes).toEqual([
      'read',
    ]);
  });

  it('authorizes, completes the connection on the next list, and refuses a second live one', async () => {
    const { tracker, toggles } = setup();
    toggles.setVariant('listTrackerConnections', 'empty');
    const answer = await tracker.authorize('p1', 'jira_cloud');
    expect(answer.authorizationUrl).not.toBeNull();
    expect(trackerConsentUrl('jira_cloud', answer.authorizationUrl ?? '')).toBe(
      answer.authorizationUrl,
    );
    expect(answer.expiresAt).toMatch(/^\d{4}-\d{2}-\d{2}T/);

    const after = await tracker.listConnections('p1');
    expect(after.items.map((item) => [item.provider, item.state])).toEqual([
      ['jira_cloud', 'active'],
    ]);
    expect(await refusalOf(tracker.authorize('p1', 'jira_cloud'))).toEqual({
      kind: 'connection_exists',
      retryAfterSeconds: null,
    });

    toggles.setVariant('authorizeTrackerConnection', 'provider-unavailable');
    expect((await refusalOf(tracker.authorize('p1', 'linear'))).kind).toBe('provider_unavailable');
  });

  it('refuses every write route for a reader while reads still answer', async () => {
    const { tracker, toggles } = setup();
    toggles.setVariant('listTrackerConnections', 'reader');
    expect((await tracker.listConnections('p1')).items).toHaveLength(1);
    expect((await tracker.getSyncStatus('p1', JIRA_ID)).state).toBe('idle');
    const calls = [
      tracker.authorize('p1', 'linear'),
      tracker.disconnect('p1', JIRA_ID, 'intent-1'),
      tracker.listResources('p1', JIRA_ID),
      tracker.previewImport('p1', JIRA_ID, { resource_id: 'jira-site-1' }),
      tracker.importIssues('p1', JIRA_ID, { resource_id: 'jira-site-1' }),
      tracker.requestSync('p1', JIRA_ID, 'intent-2'),
    ];
    for (const call of calls) {
      expect((await refusalOf(call)).kind).toBe('forbidden');
    }
  });

  it('answers resources with Vietnamese names and refuses a connection needing reauth', async () => {
    const { tracker, toggles } = setup();
    const resources = await tracker.listResources('p1', JIRA_ID);
    expect(resources.resources.map((resource) => resource.id)).toEqual([
      'jira-site-1',
      'jira-site-2',
    ]);
    expect(resources.resources[0]?.name).toContain('Thương mại Điện tử');
    expectValid('listTrackerImportResources', resources);

    toggles.setVariant('listTrackerConnections', 'jira-needs-reauth');
    expect((await refusalOf(tracker.listResources('p1', JIRA_ID))).kind).toBe('reauth_required');
  });

  it('pages the import preview through stories, epics and bugs with a cursor', async () => {
    const { tracker, toggles } = setup();
    const first = await tracker.previewImport('p1', JIRA_ID, { resource_id: 'jira-site-1' });
    expect(first.items).toHaveLength(4);
    expect(new Set(first.items.map((item) => item.kind))).toEqual(
      new Set(['epic', 'story', 'bug']),
    );
    expect(first.next_cursor).toBe('preview:4');
    expect(first.items[0]?.title).toContain('Quản lý giỏ hàng');
    expectValid('previewTrackerImport', first);

    const second = await tracker.previewImport('p1', JIRA_ID, {
      resource_id: 'jira-site-1',
      cursor: 'preview:4',
    });
    expect(second.items).toHaveLength(4);
    expect(second.next_cursor).toBeNull();
    expectValid('previewTrackerImport', second);

    expect(
      (await refusalOf(tracker.previewImport('p1', JIRA_ID, { resource_id: 'nope' }))).kind,
    ).toBe('not_offered');
    expect(
      (
        await refusalOf(
          tracker.previewImport('p1', JIRA_ID, { resource_id: 'jira-site-1', cursor: 'bogus' }),
        )
      ).kind,
    ).toBe('invalid_filter');

    toggles.setVariant('listTrackerConnections', 'linear-active');
    const linear = await tracker.listConnections('p1');
    expect(linear.items.some((item) => item.provider === 'linear')).toBe(true);
    expect(
      (
        await refusalOf(
          tracker.previewImport('p1', LINEAR_ID, { resource_id: 'linear-team-1', query: 'x' }),
        )
      ).kind,
    ).toBe('invalid_filter');
  });

  it('imports with a partial stop and resumes from the cursor', async () => {
    const { tracker, toggles } = setup();
    toggles.setVariant('importTrackerIssues', 'partial');
    const first = await tracker.importIssues('p-partial', JIRA_ID, { resource_id: 'jira-site-1' });
    expect(first).toMatchObject({
      issues_read: 4,
      requirements_created: 3,
      tracker_items: 1,
      partial: true,
      next_cursor: 'import:4',
      stop_reason: 'item_cap',
    });
    expectValid('importTrackerIssues', first);

    const resumed = await tracker.importIssues('p-partial', JIRA_ID, {
      resource_id: 'jira-site-1',
      cursor: 'import:4',
    });
    expect(resumed).toMatchObject({
      issues_read: 4,
      requirements_created: 2,
      tracker_items: 2,
      partial: false,
      next_cursor: null,
      stop_reason: null,
    });
  });

  it('imports completely, counts a re-import as unchanged, and reports parent overflow without a cursor', async () => {
    const { tracker, toggles } = setup();
    const done = await tracker.importIssues('p-done', JIRA_ID, { resource_id: 'jira-site-1' });
    expect(done).toMatchObject({
      issues_read: 8,
      requirements_created: 5,
      tracker_items: 3,
      partial: false,
      next_cursor: null,
      stop_reason: null,
    });
    const again = await tracker.importIssues('p-done', JIRA_ID, { resource_id: 'jira-site-1' });
    expect(again).toMatchObject({ issues_read: 8, requirements_created: 0, issues_unchanged: 8 });

    toggles.setVariant('importTrackerIssues', 'parent-overflow');
    const overflow = await tracker.importIssues('p-overflow', JIRA_ID, {
      resource_id: 'jira-site-1',
    });
    expect(overflow).toMatchObject({
      partial: true,
      stop_reason: 'parent_overflow',
      next_cursor: null,
    });
  });

  it('moves a sync from queued to running to a finished outcome with next_sync_at', async () => {
    const { tracker, toggles } = setup();
    const queued = await tracker.requestSync('p-sync', JIRA_ID, 'intent-sync');
    expect(queued).toMatchObject({ state: 'queued', trigger: 'manual' });
    expectValid('requestTrackerSync', queued, 202);
    expect((await tracker.getSyncStatus('p-sync', JIRA_ID)).state).toBe('running');
    const finished = await tracker.getSyncStatus('p-sync', JIRA_ID);
    expect(finished).toMatchObject({ state: 'idle', last_outcome: 'completed', last_reason: null });
    expect(finished.next_sync_at).not.toBeNull();
    expectValid('getTrackerSyncStatus', finished);

    toggles.setVariant('getTrackerSyncStatus', 'partial');
    const partial = await tracker.getSyncStatus('p-sync', JIRA_ID);
    expect(partial).toMatchObject({ last_outcome: 'partial', last_reason: 'throttled' });

    toggles.setVariant('getTrackerSyncStatus', 'failed');
    expect((await tracker.getSyncStatus('p-sync', JIRA_ID)).last_outcome).toBe('failed');
    toggles.setVariant('getTrackerSyncStatus', 'skipped-items');
    const skipped = await tracker.getSyncStatus('p-sync', JIRA_ID);
    expect(skipped).toMatchObject({ last_outcome: 'completed', last_reason: 'skipped_items' });
    toggles.setVariant('getTrackerSyncStatus', 'unknown-reason');
    const unknown = await tracker.getSyncStatus('p-sync', JIRA_ID);
    expect(unknown.last_reason).toBe('brand_new_reason');
    expect(knownSyncReason(unknown.last_reason)).toBeNull();
  });

  it('imports to an unauthorized or unavailable stop without a shared HTTP refusal', async () => {
    const { tracker, toggles } = setup();
    toggles.setVariant('importTrackerIssues', 'stop-unauthorized');
    const unauthorized = await tracker.importIssues('p-stop', JIRA_ID, {
      resource_id: 'jira-site-1',
    });
    expect(unauthorized).toMatchObject({ partial: true, stop_reason: 'unauthorized' });

    toggles.setVariant('importTrackerIssues', 'stop-unavailable');
    const unavailable = await tracker.importIssues('p-stop', JIRA_ID, {
      resource_id: 'jira-site-1',
    });
    expect(unavailable).toMatchObject({ partial: true, stop_reason: 'unavailable' });
    expectValid('importTrackerIssues', unavailable);

    toggles.setVariant('importTrackerIssues', 'unavailable');
    expect(
      (await refusalOf(tracker.importIssues('p-stop', JIRA_ID, { resource_id: 'jira-site-1' })))
        .kind,
    ).toBe('unavailable');
  });

  it('finishes a sync with failure reasons that shared HTTP refusals do not shadow', async () => {
    const { tracker, toggles } = setup();
    await tracker.requestSync('p-sync-2', JIRA_ID, 'intent-sync-2');
    expect((await tracker.getSyncStatus('p-sync-2', JIRA_ID)).state).toBe('running');
    for (const [variant, reason] of [
      ['sync-unauthorized', 'unauthorized'],
      ['sync-forbidden', 'forbidden'],
      ['sync-unavailable', 'unavailable'],
    ] as const) {
      toggles.setVariant('getTrackerSyncStatus', variant);
      const status = await tracker.getSyncStatus('p-sync-2', JIRA_ID);
      expect(status).toMatchObject({ last_outcome: 'failed', last_reason: reason });
      expectValid('getTrackerSyncStatus', status);
    }

    toggles.setVariant('getTrackerSyncStatus', 'forbidden');
    expect((await refusalOf(tracker.getSyncStatus('p-sync-3', JIRA_ID))).kind).toBe('forbidden');
  });

  it('refuses a sync needing reauth or missing a selection', async () => {
    const { tracker, toggles } = setup();
    toggles.setVariant('requestTrackerSync', 'selection-required');
    expect((await refusalOf(tracker.requestSync('p-sel', JIRA_ID, 'k1'))).kind).toBe(
      'selection_required',
    );
    toggles.setVariant('requestTrackerSync', null);

    toggles.setVariant('listTrackerConnections', 'jira-needs-reauth');
    expect((await refusalOf(tracker.requestSync('p-reauth', JIRA_ID, 'k2'))).kind).toBe(
      'reauth_required',
    );

    toggles.setVariant('listTrackerConnections', 'empty');
    await tracker.authorize('p-new', 'jira_cloud');
    await tracker.listConnections('p-new');
    expect((await refusalOf(tracker.requestSync('p-new', JIRA_ID, 'k3'))).kind).toBe(
      'selection_required',
    );
  });

  it('disconnects a connection so later resource and sync reads answer not found', async () => {
    const { tracker } = setup();
    await tracker.disconnect('p1', JIRA_ID, 'intent-1');
    const listed = await tracker.listConnections('p1');
    const states = listed.items.map((item: TrackerConnectionDto) => [item.provider, item.state]);
    expect(states).toEqual([['jira_cloud', 'disconnected']]);
    expect((await refusalOf(tracker.listResources('p1', JIRA_ID))).kind).toBe('not_found');
    expect((await refusalOf(tracker.getSyncStatus('p1', JIRA_ID))).kind).toBe('not_found');
  });
});
