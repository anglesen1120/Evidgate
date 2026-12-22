import { TestBed } from '@angular/core/testing';
import type { TrackerSyncStatusDto } from '@evidgate/sdk';
import { provideLayoutTestStubs } from '../../shared/testing/layout.testing';
import { COUNTS, deferred, refused, setupTrackerWork, sync } from './tracker-work.testing';

const PILL = '[data-sync-line] .status-pill';
const SENTENCE = '[data-sync-line] p';

describe('tracker sync status', () => {
  provideLayoutTestStubs();
  beforeEach(() => vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] }));
  afterEach(() => {
    vi.useRealTimers();
    document.body.replaceChildren();
  });

  it('follows queued, running and completed, then stops polling', async () => {
    const { work, data, advance, announced } = await setupTrackerWork({
      syncs: [sync({ state: 'queued' }), sync({ state: 'running' }), sync()],
    });
    await advance();
    expect(await work.text(PILL)).toContain('Queued');

    await advance(2_000);
    expect(await work.text(PILL)).toContain('Syncing');
    expect(await work.text(SENTENCE)).toBe('Reading from Jira Cloud.');

    await advance(2_000);
    expect(await work.text(PILL)).toContain('Up to date');
    expect(await work.hasClass(PILL, 'status-pill--success')).toBe(true);
    expect(await announced()).toBe('Up to date. The last sync finished.');
    await advance(60_000);
    expect(data.getSyncStatus).toHaveBeenCalledTimes(3);
  });

  it('slows polling after 30 s and stops it when the card goes away', async () => {
    const { data, advance } = await setupTrackerWork({ syncs: [sync({ state: 'running' })] });
    await advance(30_000);
    expect(data.getSyncStatus).toHaveBeenCalledTimes(16);
    await advance(20_000);
    expect(data.getSyncStatus).toHaveBeenCalledTimes(18);

    TestBed.resetTestingModule();
    await vi.advanceTimersByTimeAsync(60_000);
    expect(data.getSyncStatus).toHaveBeenCalledTimes(18);
  });

  const outcomes: readonly [string, Partial<TrackerSyncStatusDto>, string, string, string][] = [
    [
      'a failed run',
      { last_outcome: 'failed', last_reason: 'unavailable' },
      'Sync failed',
      'status-pill--danger',
      'Jira Cloud could not be reached.',
    ],
    [
      'a partial run',
      { last_outcome: 'partial', last_reason: 'deadline' },
      'Partly synced',
      'status-pill--warning',
      'The run ran out of time. What was not read was left unchanged.',
    ],
    [
      'a reason this page does not know',
      { last_outcome: 'failed', last_reason: 'brand_new_reason' },
      'Sync failed',
      'status-pill--danger',
      'The sync could not finish.',
    ],
    [
      'a completed run that skipped issues',
      { last_reason: 'skipped_items' },
      'Completed with skips',
      'status-pill--warning',
      'Some issues were skipped.',
    ],
    [
      'a throttle wait that has not passed',
      { last_outcome: 'partial', last_reason: 'throttled' },
      'Waiting',
      'status-pill--warning',
      'Jira Cloud asked us to wait.',
    ],
    [
      'a connection that never ran',
      { last_outcome: null, last_completed_at: null, next_sync_at: null },
      'Not synced yet',
      'status-pill--neutral',
      'Import once to choose what sync keeps up to date.',
    ],
  ];

  it.each(outcomes)('describes %s', async (_name, status, label, tone, sentence) => {
    const { work, advance } = await setupTrackerWork({ syncs: [sync(status)] });
    await advance();

    expect(await work.text(PILL)).toContain(label);
    expect(await work.hasClass(PILL, tone)).toBe(true);
    expect(await work.text(SENTENCE)).toBe(sentence);
  });

  it('asks a connection that never synced and needs reauth to reconnect first', async () => {
    const { work, advance } = await setupTrackerWork({
      state: 'needs_reauth',
      syncs: [sync({ last_outcome: null, last_completed_at: null, next_sync_at: null })],
    });
    await advance();

    expect(await work.text(PILL)).toContain('Not synced yet');
    expect(await work.text(SENTENCE)).toBe(
      'Reconnect Jira Cloud first. Then import once to choose what sync keeps up to date.',
    );
  });

  it('offers Sync now only once something was imported or run', async () => {
    const { work, advance } = await setupTrackerWork({
      syncs: [sync({ last_outcome: null, last_completed_at: null, next_sync_at: null })],
    });
    await advance();

    expect(await work.exists('[data-sync-now]')).toBe(false);
    expect(await work.exists('[data-sync-counts]')).toBe(false);
  });

  it('queues a run, stays busy without sending twice, and shows the finished counts', async () => {
    const { work, data, advance } = await setupTrackerWork({
      syncs: [sync(), sync({ last_counts: { ...sync().last_counts, created: 9 } })],
    });
    data.requestSync.mockResolvedValue(sync({ state: 'queued', trigger: 'manual' }));
    await advance();
    await work.click('[data-sync-now]');
    await advance();

    expect(await work.text('[data-sync-now]')).toBe('Sync in progress');
    expect(await work.attribute('[data-sync-now]', 'aria-disabled')).toBe('true');
    await work.click('[data-sync-now]');
    expect(data.requestSync).toHaveBeenCalledTimes(1);

    await advance(2_000);
    expect(await work.text('[data-sync-now]')).toBe('Sync now');
    expect(await work.count('[data-sync-counts]', 'created')).toBe('9');
  });

  it('treats a 202 during a throttle wait as an answer, not an error', async () => {
    const waiting = sync({ last_outcome: 'partial', last_reason: 'throttled' });
    const { work, data, advance, announced } = await setupTrackerWork({ syncs: [waiting] });
    data.requestSync.mockResolvedValue(waiting);
    await advance();
    await work.click('[data-sync-now]');
    await advance();

    expect(await announced()).toBe('Still waiting for Jira Cloud; nothing new was queued.');
    expect(await work.exists('[data-sync-notice]')).toBe(false);
    expect(await work.text(PILL)).toContain('Waiting');
  });

  it('says to import first when nothing was selected yet', async () => {
    const { work, data, stale, advance } = await setupTrackerWork();
    data.requestSync.mockRejectedValue(
      refused({
        kind: 'validation',
        status: 422,
        details: [{ path: '/selection', reason: 'selection_required' }],
      }),
    );
    await advance();
    await work.click('[data-sync-now]');
    await advance();

    expect(await work.text('[data-sync-notice]')).toBe('Import once first.');
    expect(await work.attribute('[data-sync-notice] [data-tone]', 'data-tone')).toBe('info');
    expect(stale).not.toHaveBeenCalled();
  });

  it('keeps the idempotency key for a lost answer and drops it after a success', async () => {
    const { work, data, advance } = await setupTrackerWork();
    data.requestSync.mockRejectedValueOnce(
      refused({ kind: 'network', status: 0, retryable: true }),
    );
    await advance();
    await work.click('[data-sync-now]');
    await advance();
    expect(await work.text('[data-sync-notice]')).toBe('Could not start sync. Try again.');

    await work.click('[data-sync-now]');
    await advance();
    await work.click('[data-sync-now]');
    await advance();

    const keys = data.requestSync.mock.calls.map((call) => call[2]);
    expect(keys[1]).toBe(keys[0]);
    expect(keys[2]).not.toBe(keys[1]);
    expect(await work.exists('[data-sync-notice]')).toBe(false);
  });

  it('re-reads the status after a lost sync answer and drops the key once a run is queued', async () => {
    const { work, data, advance } = await setupTrackerWork();
    data.requestSync.mockRejectedValueOnce(
      refused({ kind: 'network', status: 0, retryable: true }),
    );
    await advance();
    data.getSyncStatus.mockResolvedValueOnce(sync({ state: 'queued', trigger: 'manual' }));

    await work.click('[data-sync-now]');
    await advance();

    expect(await work.text(PILL)).toContain('Queued');
    expect(await work.exists('[data-sync-notice]')).toBe(false);
    expect(data.getSyncStatus).toHaveBeenCalledTimes(2);

    await advance(2_000);
    expect(await work.text(PILL)).toContain('Up to date');
    await work.click('[data-sync-now]');
    await advance();
    const keys = data.requestSync.mock.calls.map((call) => call[2]);
    expect(keys[1]).not.toBe(keys[0]);
  });

  it('keeps the failure notice and key when the re-read is an older unrelated result', async () => {
    const { work, data, advance } = await setupTrackerWork();
    data.requestSync.mockRejectedValueOnce(
      refused({ kind: 'network', status: 0, retryable: true }),
    );
    await advance();
    data.getSyncStatus.mockResolvedValueOnce(
      sync({ last_counts: { ...COUNTS, created: 9 }, last_finished_at: '2026-12-01T07:00:00Z' }),
    );

    await work.click('[data-sync-now]');
    await advance();

    expect(await work.text('[data-sync-notice]')).toBe('Could not start sync. Try again.');
    await work.click('[data-sync-now]');
    await advance();
    const keys = data.requestSync.mock.calls.map((call) => call[2]);
    expect(keys[1]).toBe(keys[0]);
  });

  it('drops the failure notice and key when the re-read shows a run finished near the request', async () => {
    vi.setSystemTime(new Date('2026-12-22T10:00:00Z'));
    const { work, data, advance } = await setupTrackerWork();
    data.requestSync.mockRejectedValueOnce(
      refused({ kind: 'network', status: 0, retryable: true }),
    );
    await advance();
    data.getSyncStatus.mockResolvedValueOnce(
      sync({ last_finished_at: '2026-12-22T09:59:58Z', last_completed_at: '2026-12-22T09:59:58Z' }),
    );

    await work.click('[data-sync-now]');
    await advance();

    expect(await work.exists('[data-sync-notice]')).toBe(false);
    await work.click('[data-sync-now]');
    await advance();
    const keys = data.requestSync.mock.calls.map((call) => call[2]);
    expect(keys[1]).not.toBe(keys[0]);
  });

  it('does not re-read the status after a throttled sync refusal', async () => {
    const { work, data, advance } = await setupTrackerWork();
    data.requestSync.mockRejectedValueOnce(
      refused({ kind: 'rate_limited', status: 429, retryAfterSeconds: 15 }),
    );
    await advance();
    expect(data.getSyncStatus).toHaveBeenCalledTimes(1);

    await work.click('[data-sync-now]');
    await advance();

    expect(data.getSyncStatus).toHaveBeenCalledTimes(1);
    expect(await work.text('[data-sync-notice]')).toBe('Could not start sync. Try again.');
    expect(await work.attribute('[data-sync-now]', 'aria-disabled')).toBe('true');
  });

  it('keeps the sync failure wait and message when the follow-up read fails', async () => {
    const { work, data, advance, announced } = await setupTrackerWork();
    data.requestSync.mockRejectedValueOnce(
      refused({ kind: 'unavailable', status: 503, retryable: true, retryAfterSeconds: 30 }),
    );
    await advance();
    data.getSyncStatus.mockRejectedValueOnce(
      refused({ kind: 'network', status: 0, retryable: true }),
    );

    await work.click('[data-sync-now]');
    await advance();

    expect(await work.text('[data-sync-notice]')).toBe('Could not start sync. Try again.');
    expect(await announced()).toBe('Could not start sync. Try again.');
    expect(await work.exists('[data-sync-error]')).toBe(false);
    expect(await work.attribute('[data-sync-now]', 'aria-disabled')).toBe('true');

    await advance(10_000);
    await work.click('[data-sync-now]');
    await advance();
    expect(data.requestSync).toHaveBeenCalledTimes(1);
  });

  it('keeps the notice and key when the re-read shows the finish held at send', async () => {
    vi.setSystemTime(new Date('2026-12-22T10:00:00Z'));
    const finished = '2026-12-22T09:59:58Z';
    const held = sync({ last_finished_at: finished, last_completed_at: finished });
    const { work, data, advance } = await setupTrackerWork({ syncs: [held] });
    await advance();
    data.requestSync.mockRejectedValueOnce(
      refused({ kind: 'network', status: 0, retryable: true }),
    );
    data.getSyncStatus.mockResolvedValueOnce(held);

    await work.click('[data-sync-now]');
    await advance();

    expect(await work.text('[data-sync-notice]')).toBe('Could not start sync. Try again.');
    await work.click('[data-sync-now]');
    await advance();
    const keys = data.requestSync.mock.calls.map((call) => call[2]);
    expect(keys[1]).toBe(keys[0]);
  });

  it('keeps the first attempt for a reused key when a run finishes after it', async () => {
    vi.setSystemTime(new Date('2026-12-22T10:00:00Z'));
    const { work, data, advance } = await setupTrackerWork();
    await advance();
    data.requestSync.mockRejectedValue(refused({ kind: 'network', status: 0, retryable: true }));
    data.getSyncStatus.mockRejectedValueOnce(
      refused({ kind: 'network', status: 0, retryable: true }),
    );

    await work.click('[data-sync-now]');
    await advance();
    await advance(20_000);
    const finished = '2026-12-22T10:00:02Z';
    data.getSyncStatus.mockResolvedValueOnce(
      sync({ last_finished_at: finished, last_completed_at: finished }),
    );
    await work.click('[data-sync-now]');
    await advance();

    expect(await work.exists('[data-sync-notice]')).toBe(false);
    await work.click('[data-sync-now]');
    await advance();
    const keys = data.requestSync.mock.calls.map((call) => call[2]);
    expect(keys[1]).toBe(keys[0]);
    expect(keys[2]).not.toBe(keys[1]);
  });

  it('polls fast again after the follow-up read of a refused sync', async () => {
    const { work, data, advance } = await setupTrackerWork();
    await advance();
    await advance(31_000);
    data.requestSync.mockRejectedValueOnce(
      refused({ kind: 'network', status: 0, retryable: true }),
    );
    data.getSyncStatus.mockResolvedValueOnce(sync({ state: 'queued', trigger: 'manual' }));

    await work.click('[data-sync-now]');
    await advance();
    const calls = data.getSyncStatus.mock.calls.length;
    await advance(2_000);

    expect(data.getSyncStatus.mock.calls.length).toBe(calls + 1);
  });

  it('keeps a running sync wait when a later status read fails without Retry-After', async () => {
    const { work, data, advance } = await setupTrackerWork({
      syncs: [sync(), sync({ state: 'queued' }), sync()],
    });
    await advance();
    data.requestSync.mockRejectedValueOnce(
      refused({ kind: 'unavailable', status: 503, retryable: true, retryAfterSeconds: 30 }),
    );
    await work.click('[data-sync-now]');
    await advance();
    data.getSyncStatus.mockRejectedValueOnce(
      refused({ kind: 'network', status: 0, retryable: true }),
    );
    await advance(2_000);
    await advance(2_000);

    expect(await work.text(PILL)).toContain('Up to date');
    expect(await work.attribute('[data-sync-now]', 'aria-disabled')).toBe('true');
  });

  it('reports a spent grant once, however often the server repeats it', async () => {
    const { work, data, stale, advance } = await setupTrackerWork({
      syncs: [sync({ last_outcome: 'failed', last_reason: 'needs_reauth' })],
    });
    data.requestSync.mockRejectedValue(
      refused({ kind: 'conflict', code: 'tracker_reauth_required' }),
    );
    await advance();
    await work.click('[data-sync-now]');
    await advance();

    expect(stale).toHaveBeenCalledTimes(1);
  });

  it('does not report a reconnect the card already asks for', async () => {
    const { work, stale, advance } = await setupTrackerWork({
      state: 'needs_reauth',
      syncs: [sync({ last_outcome: 'failed', last_reason: 'unauthorized' })],
    });
    await advance();

    expect(await work.text(SENTENCE)).toBe('Jira Cloud needs to be reconnected.');
    expect(await work.exists('[data-sync-now]')).toBe(false);
    expect(await work.exists('[data-open-import]')).toBe(false);
    expect(stale).not.toHaveBeenCalled();
  });

  it('shows a reader the status and no write control', async () => {
    const { work, advance } = await setupTrackerWork({ canWrite: false });
    await advance();

    expect(await work.text(PILL)).toContain('Up to date');
    expect(await work.exists('[data-sync-now]')).toBe(false);
    expect(await work.exists('[data-open-import]')).toBe(false);
  });

  it('keeps the status and drops the writes below the desktop width', async () => {
    const { work, desktop, advance } = await setupTrackerWork();
    await advance();
    desktop.set(false);
    await advance();

    expect(await work.text(PILL)).toContain('Up to date');
    expect(await work.exists('[data-sync-now]')).toBe(false);
    expect(await work.exists('[data-open-import]')).toBe(false);
  });

  it('offers a retry when the status cannot be read', async () => {
    const { work, data, fixture, advance } = await setupTrackerWork();
    data.getSyncStatus.mockRejectedValueOnce(refused({ kind: 'unexpected', status: 500 }));
    fixture.componentRef.setInput('connectionId', 'c2');
    await advance();
    expect(await work.text('[data-sync-error]')).toContain('Could not load sync status.');

    await work.click('[data-sync-error] button');
    await advance();
    expect(await work.exists('[data-sync-error]')).toBe(false);
    expect(await work.text(PILL)).toContain('Up to date');
  });

  it('moves focus to the section heading when the status retry loads again', async () => {
    const { work, data, fixture, advance } = await setupTrackerWork();
    data.getSyncStatus.mockRejectedValueOnce(refused({ kind: 'unexpected', status: 500 }));
    fixture.componentRef.setInput('connectionId', 'c2');
    await advance();
    const host = fixture.nativeElement as HTMLElement;
    const retry = host.querySelector<HTMLButtonElement>('[data-sync-error] button');
    expect(retry).not.toBeNull();
    retry?.focus();
    expect(document.activeElement).toBe(retry);

    await work.click('[data-sync-error] button');
    await advance();

    expect(await work.exists('[data-sync-error]')).toBe(false);
    expect(document.activeElement).toBe(
      host.querySelector('app-tracker-sync-status [tabindex="-1"]'),
    );
    expect(document.activeElement).not.toBe(document.body);
  });

  it('drops the answer of the connection shown before', async () => {
    const { work, data, fixture, advance } = await setupTrackerWork();
    const slow = deferred<TrackerSyncStatusDto>();
    data.getSyncStatus.mockReturnValueOnce(slow.promise);
    fixture.componentRef.setInput('connectionId', 'c2');
    fixture.detectChanges();
    fixture.componentRef.setInput('connectionId', 'c3');
    await advance();
    slow.resolve(sync({ last_outcome: 'failed', last_reason: 'unavailable' }));
    await advance();

    expect(await work.text(PILL)).toContain('Up to date');
  });
});
