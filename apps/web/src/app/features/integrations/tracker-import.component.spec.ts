import type { TrackerImportPreviewResponse, TrackerImportResponse } from '@evidgate/sdk';
import { provideLayoutTestStubs } from '../../shared/testing/layout.testing';
import {
  deferred,
  imported,
  issue,
  previewPage,
  refused,
  setupTrackerWork,
  type TrackerSetupOptions,
} from './tracker-work.testing';

const VERDICT = '[data-verdict] [data-tone]';
const TWO_SITES = [
  { id: 'site-1', name: 'Minh Châu' },
  { id: 'site-2', name: 'Sandbox' },
];

function retryButtonOf(fixture: { nativeElement: HTMLElement }): HTMLButtonElement {
  const button = fixture.nativeElement.querySelector<HTMLButtonElement>('app-retry-after button');
  if (button === null) throw new Error('No retry button rendered');
  return button;
}

describe('tracker import', () => {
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

  it('asks the tracker nothing until the writer opens the form', async () => {
    const { work, data, advance } = await setupTrackerWork();
    await advance();
    expect(data.listResources).not.toHaveBeenCalled();

    await work.click('[data-open-import]');
    await advance();

    expect(data.listResources).toHaveBeenCalledTimes(1);
    expect(await work.exists('input[data-field="epic_ref"]')).toBe(true);
    expect(await work.exists('input[data-field="cycle_ref"]')).toBe(false);
    expect(await work.exists('[data-import]')).toBe(false);
  });

  it('previews what would be written, sending only the filled fields, and writes nothing', async () => {
    const { work, data, advance } = await opened({ provider: 'linear' });
    data.previewImport.mockResolvedValueOnce({
      items: [
        issue('LIN-1', { title: '<img src=x>' }),
        issue('LIN-2', { becomes: 'tracker_item' }),
      ],
      next_cursor: null,
    });
    await work.type('bug_label', ' bug ');
    await work.type('cycle_ref', '  ');
    await work.click('[data-preview]');
    await advance();

    const body = data.previewImport.mock.calls[0]?.[2];
    expect(body).toEqual({ resource_id: 'site-1', bug_label: 'bug' });
    const table = await work.text('app-data-table');
    expect(table).toContain('<img src=x>');
    expect(table).toContain('Excerpt LIN-2');
    expect(table).toContain('Tracker item only');
    expect(data.importIssues).not.toHaveBeenCalled();
    expect(await work.exists('[data-verdict]')).toBe(false);
  });

  it('asks for a site before calling the tracker when several are offered', async () => {
    const { work, data, advance } = await opened({ resources: TWO_SITES });
    await work.click('[data-preview]');
    await advance();

    expect(await work.text('[data-field-error="resource_id"]')).toBe('Choose a site.');
    expect(data.previewImport).not.toHaveBeenCalled();

    await work.chooseResource('Sandbox');
    await work.click('[data-preview]');
    await advance();
    expect(data.previewImport.mock.calls[0]?.[2]).toEqual({ resource_id: 'site-2' });
  });

  it('appends the next page on Show more', async () => {
    const { work, data, advance } = await opened();
    data.previewImport.mockResolvedValueOnce(previewPage(['PAY-1'], 'next-1'));
    data.previewImport.mockResolvedValueOnce(previewPage(['PAY-2']));
    await work.click('[data-preview]');
    await advance();
    expect(await work.text('[data-more-note]')).toContain('Import reads all matches');

    await work.click('[data-show-more]');
    await advance();

    expect(data.previewImport.mock.calls[1]?.[2]).toEqual({
      resource_id: 'site-1',
      cursor: 'next-1',
    });
    const table = await work.text('app-data-table');
    expect(table).toContain('PAY-1');
    expect(table).toContain('PAY-2');
    expect(await work.exists('[data-show-more]')).toBe(false);
  });

  it('offers no import when nothing matches', async () => {
    const { work, data, advance } = await opened();
    data.previewImport.mockResolvedValueOnce(previewPage([]));
    await work.click('[data-preview]');
    await advance();

    expect(await work.text('[data-preview-empty]')).toContain('No issues match');
    expect(await work.exists('[data-import]')).toBe(false);
  });

  it('discards the preview when a filter changes, including an answer still on the way', async () => {
    const { work, data, advance } = await previewed();
    expect(await work.exists('[data-import]')).toBe(true);
    await work.type('epic_ref', 'PAY-9');
    await advance();
    expect(await work.exists('app-data-table')).toBe(false);

    const slow = deferred<TrackerImportPreviewResponse>();
    data.previewImport.mockReturnValueOnce(slow.promise);
    await work.click('[data-preview]');
    await work.type('epic_ref', 'PAY-10');
    slow.resolve(previewPage(['OLD-1']));
    await advance();

    expect(await work.exists('app-data-table')).toBe(false);
    expect(await work.attribute('[data-preview]', 'aria-disabled')).toBe('false');
  });

  it('drops an answer that arrives after the connection changed', async () => {
    const { work, data, fixture, advance } = await opened();
    const slow = deferred<TrackerImportPreviewResponse>();
    data.previewImport.mockReturnValueOnce(slow.promise);
    await work.click('[data-preview]');
    fixture.componentRef.setInput('connectionId', 'c2');
    await advance();
    slow.resolve(previewPage(['OLD-1']));
    await advance();

    expect(await work.exists('app-data-table')).toBe(false);
    expect(await work.exists('[data-open-import]')).toBe(true);
  });

  it('shows the finished counts, moves focus to them and reads sync again', async () => {
    const { work, data, advance } = await previewed();
    const reads = data.getSyncStatus.mock.calls.length;
    await work.click('[data-import]');
    await advance();

    expect(await work.attribute(VERDICT, 'data-tone')).toBe('success');
    expect(await work.text('[data-verdict]')).toContain('Import finished');
    expect(await work.count('app-tracker-import-result', 'read')).toBe('4');
    expect(await work.count('app-tracker-import-result', 'created')).toBe('3');
    expect(await work.count('app-tracker-import-result', 'tracker_items')).toBe('1');
    expect(await work.focused('app-tracker-import-result h4')).toBe(true);
    expect(await work.exists('app-data-table')).toBe(false);
    expect(data.getSyncStatus).toHaveBeenCalledTimes(reads + 1);
  });

  it('warns when a finished import skipped issues', async () => {
    const { work, data, advance } = await previewed();
    data.importIssues.mockResolvedValueOnce(imported({ skipped: 2, parents_unresolved: 1 }));
    await work.click('[data-import]');
    await advance();

    expect(await work.attribute(VERDICT, 'data-tone')).toBe('warning');
    expect(await work.text('[data-verdict]')).toContain('but some issues were skipped');
    expect(await work.count('app-tracker-import-result', 'skipped')).toBe('2');
    expect(await work.count('app-tracker-import-result', 'parents')).toBe('1');
  });

  const stops: readonly [
    NonNullable<TrackerImportResponse['stop_reason']>,
    string | null,
    string,
    'continue' | 'restart' | 'none',
  ][] = [
    ['item_cap', 'cur-1', 'reached the limit for one run', 'continue'],
    ['throttled', 'cur-1', 'asked us to slow down', 'continue'],
    ['deadline', 'cur-1', 'ran out of time', 'continue'],
    ['unavailable', null, 'could not be reached', 'restart'],
    ['unauthorized', 'cur-1', 'refused access', 'continue'],
    ['parent_overflow', null, 'waiting for their parent', 'none'],
  ];

  it.each(stops)('never calls a %s stop a success', async (stop, cursor, reason, next) => {
    const { work, data, advance } = await previewed();
    data.importIssues.mockResolvedValueOnce(
      imported({ partial: true, stop_reason: stop, next_cursor: cursor }),
    );
    await work.click('[data-import]');
    await advance();

    expect(await work.attribute(VERDICT, 'data-tone')).toBe('warning');
    const verdict = await work.text('[data-verdict]');
    expect(verdict).toContain('Import stopped early');
    expect(verdict).toContain(reason);
    expect(await work.exists('[data-continue]')).toBe(next === 'continue');
    expect(await work.exists('[data-start-again]')).toBe(next === 'restart');
  });

  it('adds up the counts across continuations', async () => {
    const { work, data, advance } = await previewed();
    data.importIssues.mockResolvedValueOnce(
      imported({ skipped: 1, partial: true, stop_reason: 'item_cap', next_cursor: 'cur-1' }),
    );
    data.importIssues.mockResolvedValueOnce(
      imported({ issues_read: 2, requirements_created: 2, tracker_items: 0 }),
    );
    await work.click('[data-import]');
    await advance();
    await work.click('[data-continue]');
    await advance();

    expect(data.importIssues.mock.calls[1]?.[2]).toEqual({
      resource_id: 'site-1',
      cursor: 'cur-1',
    });
    expect(await work.count('app-tracker-import-result', 'read')).toBe('6');
    expect(await work.count('app-tracker-import-result', 'created')).toBe('5');
    expect(await work.count('app-tracker-import-result', 'skipped')).toBe('1');
    expect(await work.text('[data-verdict]')).toContain('but some issues were skipped');
    expect(await work.exists('[data-continue]')).toBe(false);
  });

  it('keeps the totals and the continuation when continuing fails', async () => {
    const { work, data, advance } = await previewed();
    data.importIssues.mockResolvedValueOnce(
      imported({ partial: true, stop_reason: 'deadline', next_cursor: 'cur-1' }),
    );
    data.importIssues.mockRejectedValueOnce(refused({ kind: 'unavailable', status: 503 }));
    await work.click('[data-import]');
    await advance();
    await work.click('[data-continue]');
    await advance();

    expect(await work.text('[data-import-error]')).toContain('Jira Cloud could not be reached');
    expect(await work.count('app-tracker-import-result', 'read')).toBe('4');
    expect(await work.exists('[data-continue]')).toBe(true);
  });

  it('reports a spent grant once and keeps what was written readable', async () => {
    const { work, data, stale, fixture, advance } = await previewed();
    data.importIssues.mockResolvedValueOnce(
      imported({ partial: true, stop_reason: 'unauthorized', next_cursor: 'cur-1' }),
    );
    data.importIssues.mockRejectedValueOnce(
      refused({ kind: 'conflict', code: 'tracker_reauth_required', status: 409 }),
    );
    await work.click('[data-import]');
    await advance();
    await work.click('[data-continue]');
    await advance();
    expect(stale).toHaveBeenCalledTimes(1);

    fixture.componentRef.setInput('connectionState', 'needs_reauth');
    await advance();
    expect(await work.count('app-tracker-import-result', 'created')).toBe('3');
    expect(await work.exists('[data-continue]')).toBe(false);
    expect(await work.exists('[data-preview]')).toBe(false);
  });

  it('marks the refused filter field and keeps the message with it', async () => {
    const { work, data, advance } = await opened();
    data.previewImport.mockRejectedValueOnce(
      refused({
        kind: 'validation',
        status: 422,
        details: [{ path: '/query', reason: 'invalid_filter' }],
      }),
    );
    await work.type('query', 'status = ');
    await work.click('[data-preview]');
    await advance();

    expect(await work.attribute('input[data-field="query"]', 'aria-invalid')).toBe('true');
    expect(await work.text('[data-field-error="query"]')).toContain('did not accept this filter');
    expect(await work.exists('[data-import-error]')).toBe(false);

    await work.type('query', 'status = Done');
    await advance();
    expect(await work.exists('[data-field-error="query"]')).toBe(false);
  });

  it('shows the counts and Continue when an import answers after the transport deadline', async () => {
    const { work, data, advance } = await previewed();
    const answer = deferred<TrackerImportResponse>();
    data.importIssues.mockReturnValueOnce(answer.promise);
    await work.click('[data-import]');
    await advance(31_000);
    answer.resolve(imported({ partial: true, stop_reason: 'deadline', next_cursor: 'import:4' }));
    await advance();

    expect(await work.attribute(VERDICT, 'data-tone')).toBe('warning');
    expect(await work.text('[data-verdict]')).toContain('ran out of time');
    expect(await work.count('app-tracker-import-result', 'created')).toBe('3');
    expect(await work.exists('[data-continue]')).toBe(true);
  });

  it('asks to import again after reconnecting on an unauthorized stop', async () => {
    const { work, data, advance } = await previewed();
    data.importIssues.mockResolvedValueOnce(
      imported({ partial: true, stop_reason: 'unauthorized', next_cursor: 'cur-1' }),
    );
    await work.click('[data-import]');
    await advance();

    expect(await work.text('[data-verdict]')).toContain('Reconnect, then import again.');
  });

  it('moves focus to the preview button when a throttled preview retries', async () => {
    const { work, data, advance, fixture } = await opened();
    data.previewImport
      .mockRejectedValueOnce(refused({ kind: 'rate_limited', status: 429, retryAfterSeconds: 20 }))
      .mockReturnValueOnce(deferred<TrackerImportPreviewResponse>().promise);
    await work.click('[data-preview]');
    await advance();
    await advance(20_000);
    const retryButton = retryButtonOf(fixture);
    retryButton.focus();
    expect(document.activeElement).toBe(retryButton);

    await work.click('app-retry-after button');
    await advance();

    expect(await work.exists('app-retry-after')).toBe(false);
    expect(await work.focused('[data-preview]')).toBe(true);
    expect(document.activeElement).not.toBe(document.body);
  });

  it('moves focus to the import button when a throttled import retries', async () => {
    const { work, data, advance, fixture } = await previewed();
    data.importIssues
      .mockRejectedValueOnce(refused({ kind: 'rate_limited', status: 429, retryAfterSeconds: 15 }))
      .mockReturnValueOnce(deferred<TrackerImportResponse>().promise);
    await work.click('[data-import]');
    await advance();
    await advance(15_000);
    const retryButton = retryButtonOf(fixture);
    retryButton.focus();
    expect(document.activeElement).toBe(retryButton);

    await work.click('app-retry-after button');
    await advance();

    expect(await work.exists('app-retry-after')).toBe(false);
    expect(await work.focused('[data-import]')).toBe(true);
    expect(document.activeElement).not.toBe(document.body);
  });

  it('leaves the throttled preview announcement to the retry-after panel', async () => {
    const { work, data, advance, announced } = await opened();
    data.previewImport.mockRejectedValueOnce(
      refused({ kind: 'rate_limited', status: 429, retryAfterSeconds: 20 }),
    );
    await work.click('[data-preview]');
    await advance();

    expect(await work.exists('app-retry-after')).toBe(true);
    expect(await announced()).toBe('');
  });

  it('waits out Retry-After and then repeats the refused preview', async () => {
    const { work, data, advance } = await opened();
    data.previewImport.mockRejectedValueOnce(
      refused({ kind: 'rate_limited', status: 429, retryAfterSeconds: 20 }),
    );
    await work.click('[data-preview]');
    await advance();
    expect(await work.exists('app-retry-after')).toBe(true);
    expect(await work.attribute('[data-preview]', 'aria-disabled')).toBe('true');

    await advance(20_000);
    await work.click('app-retry-after button');
    await advance();

    expect(data.previewImport).toHaveBeenCalledTimes(2);
    expect(await work.exists('app-retry-after')).toBe(false);
    expect(await work.exists('app-data-table')).toBe(true);
  });

  it('offers a retry when the sites cannot be listed', async () => {
    const { work, data, advance } = await setupTrackerWork();
    data.listResources.mockRejectedValueOnce(refused({ kind: 'network', status: 0 }));
    await work.click('[data-open-import]');
    await advance();
    expect(await work.exists('[data-preview]')).toBe(false);

    await work.click('[data-resources-error] button');
    await advance();
    expect(await work.exists('[data-preview]')).toBe(true);
  });

  it.each(['network', 'rate_limited'] as const)(
    'moves focus to the heading when the sites retry starts after a %s failure',
    async (kind) => {
      const { work, data, fixture, advance } = await setupTrackerWork();
      data.listResources.mockRejectedValueOnce(
        kind === 'rate_limited'
          ? refused({ kind: 'rate_limited', status: 429, retryAfterSeconds: 20 })
          : refused({ kind: 'network', status: 0 }),
      );
      await work.click('[data-open-import]');
      await advance(kind === 'rate_limited' ? 20_000 : 0);
      const host = fixture.nativeElement as HTMLElement;
      const retry = host.querySelector<HTMLButtonElement>('[data-resources-error] button');
      expect(retry).not.toBeNull();
      retry?.focus();
      expect(document.activeElement).toBe(retry);

      await work.click('[data-resources-error] button');
      await advance();

      expect(await work.exists('[data-resources-error]')).toBe(false);
      expect(await work.exists('[data-preview]')).toBe(true);
      expect(document.activeElement).toBe(host.querySelector('app-tracker-import [tabindex="-1"]'));
      expect(document.activeElement).not.toBe(document.body);
    },
  );
});
