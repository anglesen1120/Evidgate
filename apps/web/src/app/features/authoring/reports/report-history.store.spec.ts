// Paging edges of the report history: project switches, empty later pages, concurrent actions.
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { TestReportListResponse, TestReportSummaryDto } from '@evidgate/sdk';
import type { Mock } from 'vitest';
import { ReportsDataService } from '../../../core/data/reports-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { ReportHistoryStore } from './report-history.store';
import { deferred } from './report-qa.testing';

function summary(id: string): TestReportSummaryDto {
  return {
    report_id: id,
    job_id: 'job-' + id,
    scope_kind: 'feature_nodes',
    language: 'en',
    content_hash: 'sha256:' + 'a'.repeat(64),
    created_at: '2026-11-01T12:00:00Z',
  };
}

describe('ReportHistoryStore boundaries', () => {
  afterEach(() => TestBed.resetTestingModule());

  function storeWith(list: Mock<ReportsDataService['listReports']>) {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        ReportHistoryStore,
        { provide: ReportsDataService, useValue: { listReports: list } },
        { provide: SessionStore, useValue: { onSessionEnd: () => () => undefined } },
      ],
    });
    return TestBed.inject(ReportHistoryStore);
  }

  it('drops a pending read when another project opens and never shows the old project rows', async () => {
    const p1 = deferred<TestReportListResponse>();
    let p1Signal: AbortSignal | undefined;
    const list = vi.fn<ReportsDataService['listReports']>((project, _query, signal) => {
      if (project === 'p1') {
        p1Signal = signal;
        return p1.promise;
      }
      return Promise.resolve({ items: [summary('row-p2')], next_cursor: null });
    });
    const store = storeWith(list);
    const first = store.open('p1');
    await store.open('p2');
    expect(p1Signal?.aborted).toBe(true);
    p1.resolve({ items: [summary('row-p1')], next_cursor: null });
    await first;
    expect(store.rows().map((row) => row.report_id)).toEqual(['row-p2']);
    expect(store.page()).toBe(1);
  });

  it('keeps the pager for an empty later page and returns to the filled first page', async () => {
    const list = vi
      .fn<ReportsDataService['listReports']>()
      .mockResolvedValueOnce({ items: [summary('a')], next_cursor: 'after:a' })
      .mockResolvedValueOnce({ items: [], next_cursor: null })
      .mockResolvedValueOnce({ items: [summary('a')], next_cursor: 'after:a' });
    const store = storeWith(list);
    await store.open('p1');
    await store.next();
    expect(store.page()).toBe(2);
    expect(store.rows()).toEqual([]);
    expect(store.hasNext()).toBe(false);
    expect(store.loading()).toBe(false);

    await store.previous();
    expect(store.page()).toBe(1);
    expect(store.rows().map((row) => row.report_id)).toEqual(['a']);
  });

  it('ignores next, refresh and size changes while a read is in flight', async () => {
    const second = deferred<TestReportListResponse>();
    const list = vi
      .fn<ReportsDataService['listReports']>()
      .mockResolvedValueOnce({ items: [summary('a')], next_cursor: 'after:a' })
      .mockImplementationOnce(() => second.promise);
    const store = storeWith(list);
    await store.open('p1');
    const next = store.next();
    const again = store.next();
    const refresh = store.refresh();
    const size = store.setPageSize(50);
    expect(list).toHaveBeenCalledTimes(2);
    second.resolve({ items: [summary('b')], next_cursor: null });
    await Promise.all([next, again, refresh, size]);
    expect(store.rows().map((row) => row.report_id)).toEqual(['b']);
    expect(store.pageSize()).toBe(20);
  });

  it('refuses a backward cursor that points at an already visited page', async () => {
    const list = vi
      .fn<ReportsDataService['listReports']>()
      .mockResolvedValueOnce({ items: [summary('a')], next_cursor: 'after:a' })
      .mockResolvedValueOnce({ items: [summary('b')], next_cursor: 'after:b' })
      .mockResolvedValueOnce({ items: [summary('c')], next_cursor: 'after:a' });
    const store = storeWith(list);
    await store.open('p1');
    await store.next();
    await store.next();
    expect(store.page()).toBe(2);
    expect(store.rows().map((row) => row.report_id)).toEqual(['b']);
    expect(store.pageError()?.code).toBe('cursor_repeated');
  });

  it('drops duplicate rows a server repeats inside one page', async () => {
    const list = vi.fn<ReportsDataService['listReports']>().mockResolvedValueOnce({
      items: [summary('a'), summary('a'), summary('b')],
      next_cursor: null,
    });
    const store = storeWith(list);
    await store.open('p1');
    expect(store.rows().map((row) => row.report_id)).toEqual(['a', 'b']);
  });
});
