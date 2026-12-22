// Boundaries of the tracker import and sync block: repeated stops, hostile/unknown values from the
// server, session expiry mid-flight, Retry-After on a repeatable import, and doubled clicks.
import type {
  TrackerImportPreviewResponse,
  TrackerImportResponse,
  TrackerSyncStatusDto,
} from '@evidgate/sdk';
import { provideLayoutTestStubs } from '../../shared/testing/layout.testing';
import {
  deferred,
  imported,
  previewPage,
  refused,
  setupTrackerWork,
  sync,
  type TrackerSetupOptions,
} from './tracker-work.testing';

const VERDICT = '[data-verdict] [data-tone]';
const PILL = '[data-sync-line] .status-pill';
const SENTENCE = '[data-sync-line] p';

function rawImport(extra: Record<string, unknown>): TrackerImportResponse {
  return JSON.parse(JSON.stringify({ ...imported(), ...extra })) as TrackerImportResponse;
}

function rawSync(extra: Record<string, unknown>): TrackerSyncStatusDto {
  return JSON.parse(JSON.stringify({ ...sync(), ...extra })) as TrackerSyncStatusDto;
}

describe('tracker import and sync boundaries', () => {
  provideLayoutTestStubs();
  beforeEach(() => vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] }));
  afterEach(() => {
    vi.useRealTimers();
    document.body.replaceChildren();
  });

  async function opened(options: TrackerSetupOptions = {}) {
    const built = await setupTrackerWork(options);
    await built.work.click('[data-open-import]');
    await built.advance();
    return built;
  }

  async function previewed(options: TrackerSetupOptions = {}) {
    const built = await opened(options);
    await built.work.click('[data-preview]');
    await built.advance();
    return built;
  }

  it('continues an import that stops a second time and never calls the totals a success', async () => {
    const { work, data, advance } = await previewed();
    data.importIssues
      .mockResolvedValueOnce(
        imported({ skipped: 1, partial: true, stop_reason: 'throttled', next_cursor: 'cur-1' }),
      )
      .mockResolvedValueOnce(
        imported({
          issues_read: 2,
          requirements_created: 2,
          tracker_items: 0,
          partial: true,
          stop_reason: 'item_cap',
          next_cursor: 'cur-2',
        }),
      )
      .mockResolvedValueOnce(
        imported({ issues_read: 1, requirements_created: 1, tracker_items: 0 }),
      );

    await work.click('[data-import]');
    await advance();
    expect(await work.attribute(VERDICT, 'data-tone')).toBe('warning');

    await work.click('[data-continue]');
    await advance();
    expect(await work.attribute(VERDICT, 'data-tone')).toBe('warning');
    expect(await work.text('[data-verdict]')).toContain('reached the limit for one run');
    expect(await work.exists('[data-continue]')).toBe(true);

    await work.click('[data-continue]');
    await advance();

    expect(data.importIssues.mock.calls.map((call) => call[2]?.cursor)).toEqual([
      undefined,
      'cur-1',
      'cur-2',
    ]);
    expect(await work.attribute(VERDICT, 'data-tone')).toBe('warning');
    expect(await work.text('[data-verdict]')).toContain(
      'Import finished, but some issues were skipped',
    );
    expect(await work.count('app-tracker-import-result', 'read')).toBe('7');
    expect(await work.count('app-tracker-import-result', 'created')).toBe('6');
    expect(await work.count('app-tracker-import-result', 'skipped')).toBe('1');
    expect(await work.exists('[data-continue]')).toBe(false);
  });

  it('never shows an unknown or missing stop reason as a success or raw text', async () => {
    const { work, data, advance } = await previewed();
    data.importIssues
      .mockResolvedValueOnce(
        rawImport({ partial: true, next_cursor: null, stop_reason: 'brand_new_reason' }),
      )
      .mockResolvedValueOnce(imported({ partial: true, next_cursor: null, stop_reason: null }));

    for (const attempt of [1, 2]) {
      await work.click(attempt === 1 ? '[data-import]' : '[data-start-again]');
      await advance();
      expect(await work.attribute(VERDICT, 'data-tone')).toBe('warning');
      expect(await work.text('[data-verdict]')).toContain('It stopped before the end.');
      expect(await work.text('app-tracker-import')).not.toContain('brand_new_reason');
      expect(await work.exists('[data-start-again]')).toBe(true);
    }
    expect(data.importIssues).toHaveBeenCalledTimes(2);
  });

  it('keeps hostile title and excerpt text as text in the preview', async () => {
    const { work, data, advance } = await previewed();
    const long = 'PAY-' + 'X'.repeat(180);
    const title = '<script>globalThis.__trackerPwned = 1</script><img src=x onerror=alert(1)>';
    data.previewImport.mockResolvedValueOnce({
      items: previewPage(['PAY-1']).items.map((item) => ({
        ...item,
        key: long,
        title,
        body_excerpt: '<b>bold</b> ' + 'a'.repeat(180),
      })),
      next_cursor: null,
    });
    await work.click('[data-preview]');
    await advance();

    expect(await work.exists('app-tracker-import-preview img')).toBe(false);
    expect(await work.exists('app-tracker-import-preview script')).toBe(false);
    expect(await work.exists('app-tracker-import-preview b')).toBe(false);
    const table = await work.text('app-tracker-import-preview app-data-table');
    expect(table).toContain('<img src=x onerror=alert(1)>');
    expect(table).toContain('<b>bold</b>');
    expect(table).toContain(long);
  });

  it('sends only the trimmed Jira fields that were filled', async () => {
    const { work, data, advance } = await opened();
    await work.type('query', '   ');
    await work.type('project_ref', '  PAY  ');
    await work.type('epic_ref', '   ');
    await work.type('acceptance_field', '   ');
    await work.click('[data-preview]');
    await advance();

    expect(data.previewImport.mock.calls[0]?.[2]).toEqual({
      resource_id: 'site-1',
      project_ref: 'PAY',
    });
  });

  it('marks the site field when the offered site is refused as not_offered', async () => {
    const { work, data, advance } = await opened();
    data.previewImport.mockRejectedValueOnce(
      refused({
        kind: 'validation',
        status: 422,
        details: [{ path: '/resource_id', reason: 'not_offered' }],
      }),
    );

    await work.click('[data-preview]');
    await advance();

    expect(await work.attribute('hlm-select-trigger button', 'aria-invalid')).toBe('true');
    expect(await work.text('[data-field-error="resource_id"]')).toContain(
      'That site cannot be used here.',
    );
    expect(await work.exists('[data-import-error]')).toBe(false);
  });

  it('shows a refused filter panel for a 413 preview without a raw code', async () => {
    const { work, data, advance } = await opened();
    data.previewImport.mockRejectedValueOnce(
      refused({ kind: 'payload_too_large', status: 413, code: 'payload_too_large' }),
    );

    await work.click('[data-preview]');
    await advance();

    expect(await work.text('[data-import-error]')).toContain(
      'Jira Cloud did not accept this filter. Check the values.',
    );
    expect(await work.text('app-tracker-import')).not.toContain('payload_too_large');
    expect(await work.exists('[data-import]')).toBe(false);
  });

  it('repeats an import after Retry-After with the same cursor-free body', async () => {
    const { work, data, advance } = await previewed();
    data.importIssues
      .mockRejectedValueOnce(refused({ kind: 'rate_limited', status: 429, retryAfterSeconds: 15 }))
      .mockResolvedValueOnce(imported());
    await work.click('[data-import]');
    await advance();

    expect(await work.exists('app-retry-after')).toBe(true);
    expect(await work.exists('app-data-table')).toBe(true);
    expect(await work.attribute('[data-import]', 'aria-disabled')).toBe('true');

    await advance(15_000);
    await work.click('app-retry-after button');
    await advance();

    expect(data.importIssues).toHaveBeenCalledTimes(2);
    expect(data.importIssues.mock.calls[1]?.[2]).toEqual({ resource_id: 'site-1' });
    expect(await work.text('[data-verdict]')).toContain('Import finished');
    expect(await work.exists('app-data-table')).toBe(false);
  });

  it('loads the next preview page once when Show more is clicked twice', async () => {
    const { work, data, advance } = await previewed();
    data.previewImport.mockReset();
    data.previewImport.mockResolvedValueOnce(previewPage(['PAY-1'], 'next-1'));
    await work.click('[data-preview]');
    await advance();
    const slow = deferred<TrackerImportPreviewResponse>();
    data.previewImport.mockReturnValueOnce(slow.promise);

    await work.click('[data-show-more]');
    await work.click('[data-show-more]');
    slow.resolve(previewPage(['PAY-2']));
    await advance();

    expect(data.previewImport.mock.calls[1]?.[2]).toEqual({
      resource_id: 'site-1',
      cursor: 'next-1',
    });
    expect(data.previewImport.mock.calls).toHaveLength(2);
    const table = await work.text('app-data-table');
    expect(table).toContain('PAY-1');
    expect(table).toContain('PAY-2');
  });

  it('runs an import once when the import button is clicked twice', async () => {
    const { work, data, advance } = await previewed();
    const slow = deferred<TrackerImportResponse>();
    data.importIssues.mockReturnValueOnce(slow.promise);

    await work.click('[data-import]');
    await work.click('[data-import]');
    expect(data.importIssues).toHaveBeenCalledTimes(1);
    expect(await work.attribute('[data-import]', 'aria-disabled')).toBe('true');

    slow.resolve(imported());
    await advance();
    expect(await work.text('[data-verdict]')).toContain('Import finished');
  });

  it('queues nothing when Sync now is shown for a run already queued', async () => {
    const { work, data, advance } = await setupTrackerWork({
      syncs: [sync({ state: 'queued', trigger: 'manual' })],
    });
    await advance();

    expect(await work.text(PILL)).toContain('Queued');
    expect(await work.attribute('[data-sync-now]', 'aria-disabled')).toBe('true');
    await work.click('[data-sync-now]');
    await advance();
    expect(data.requestSync).not.toHaveBeenCalled();
  });

  it('stays silent and frees Sync now when starting a sync is refused with 401', async () => {
    const { work, data, advance } = await setupTrackerWork();
    data.requestSync.mockRejectedValueOnce(
      refused({ kind: 'unauthenticated', status: 401, code: 'unauthenticated' }),
    );
    await advance();
    await work.click('[data-sync-now]');
    await advance();

    expect(await work.exists('[data-sync-notice]')).toBe(false);
    expect(await work.text('[data-sync-now]')).toBe('Sync now');
    expect(await work.attribute('[data-sync-now]', 'aria-disabled')).toBe('false');
  });

  it('keeps the line and shows no error when a reload is refused with 401', async () => {
    const { work, data, fixture, advance } = await setupTrackerWork();
    await advance();
    data.getSyncStatus.mockRejectedValueOnce(
      refused({ kind: 'unauthenticated', status: 401, code: 'unauthenticated' }),
    );
    fixture.componentRef.setInput('connectionState', 'needs_reauth');
    await advance();

    expect(await work.exists('[data-sync-error]')).toBe(false);
    expect(await work.text(PILL)).toContain('Up to date');
  });

  it('reloads sync but shows no import error when an import is refused with 401', async () => {
    const { work, data, advance } = await previewed();
    const reads = data.getSyncStatus.mock.calls.length;
    data.importIssues.mockRejectedValueOnce(
      refused({ kind: 'unauthenticated', status: 401, code: 'unauthenticated' }),
    );
    await work.click('[data-import]');
    await advance();

    expect(await work.exists('[data-import-error]')).toBe(false);
    expect(await work.exists('[data-verdict]')).toBe(false);
    expect(await work.exists('app-data-table')).toBe(true);
    expect(await work.attribute('[data-import]', 'aria-disabled')).toBe('false');
    expect(data.getSyncStatus.mock.calls.length).toBeGreaterThan(reads);
  });

  it.each([
    {
      name: 'a partial run',
      extra: { last_outcome: 'partial', last_reason: 'brand_new_reason' },
    },
    {
      name: 'a completed run',
      extra: { last_outcome: 'completed', last_reason: 'brand_new_reason' },
    },
  ])('never treats an unknown reason on $name as up to date', async ({ extra }) => {
    const { work, advance } = await setupTrackerWork({ syncs: [rawSync(extra)] });
    await advance();

    expect(await work.hasClass(PILL, 'status-pill--success')).toBe(false);
    expect(await work.hasClass(PILL, 'status-pill--warning')).toBe(true);
    expect(await work.text(SENTENCE)).toBe(
      'The sync could not finish. What was not read was left unchanged.',
    );
    expect(await work.text('app-tracker-sync-status')).not.toContain('brand_new_reason');
  });

  it('labels the next instant as a try after a partial run', async () => {
    const { work, advance } = await setupTrackerWork({
      syncs: [sync({ last_outcome: 'partial', last_reason: 'deadline' })],
    });
    await advance();

    expect(await work.text('[data-next-sync] dt')).toBe('Next try');
    expect(await work.exists('[data-next-sync] time')).toBe(true);
  });

  it('labels the next instant as the next sync after a clean run', async () => {
    const { work, advance } = await setupTrackerWork();
    await advance();

    expect(await work.text('[data-next-sync] dt')).toBe('Next sync');
  });
});
