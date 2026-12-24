import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { vi, type Mock } from 'vitest';

import { ReportComparisonDataService } from '../../../core/data/report-comparison-data.service';
import { RunsDataService } from '../../../core/data/runs-data.service';
import { apiError } from '../../../shared/testing/http-data.testing';
import { runState } from '../onboarding.store.test-support';
import { ReportCompareStore } from './report-compare.store';
import { comparison, REPORT } from './report-compare.test-support';

const page = (items = [REPORT]) => Promise.resolve({ items, next_cursor: null });
const SETTLED = runState('run-1', 'evidence-1');
const WAITING = runState('run-1', null);

describe('ReportCompareStore', () => {
  let listReports: Mock;
  let getRun: Mock;
  let hidden: boolean;

  function create(): InstanceType<typeof ReportCompareStore> {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        ReportCompareStore,
        {
          provide: ReportComparisonDataService,
          useValue: { listReports, getComparison: () => Promise.resolve(comparison()) },
        },
        { provide: RunsDataService, useValue: { get: getRun } },
      ],
    });
    return TestBed.inject(ReportCompareStore);
  }

  function show(visible: boolean): void {
    hidden = !visible;
    document.dispatchEvent(new Event('visibilitychange'));
  }

  beforeEach(() => {
    vi.useFakeTimers();
    hidden = false;
    Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden });
  });
  afterEach(() => {
    Reflect.deleteProperty(document, 'hidden');
    vi.useRealTimers();
  });

  it('keeps reading after the run settled, so a late report is still found', async () => {
    getRun = vi.fn(() => Promise.resolve(SETTLED));
    listReports = vi
      .fn()
      .mockImplementationOnce(() => page([]))
      .mockImplementation(() => page());
    const store = create();
    store.start('project-1', SETTLED);
    await vi.advanceTimersByTimeAsync(0);
    expect(store.reports()).toEqual([]);

    await vi.advanceTimersByTimeAsync(2_000);
    expect(store.reports()).toEqual([REPORT]);
  });

  it('stops after its window and can then be asked to check again', async () => {
    getRun = vi.fn(() => Promise.resolve(SETTLED));
    listReports = vi.fn(() => page([]));
    const store = create();
    store.start('project-1', SETTLED);
    await vi.advanceTimersByTimeAsync(16 * 60_000);
    expect(store.stopped()).toBe(true);

    listReports.mockImplementation(() => page());
    store.checkNow();
    await vi.advanceTimersByTimeAsync(0);
    expect(store.reports()).toEqual([REPORT]);
  });

  it('retries a failed report read after the tab is hidden and shown again', async () => {
    getRun = vi.fn().mockResolvedValueOnce(WAITING).mockResolvedValue(SETTLED);
    listReports = vi
      .fn()
      .mockImplementationOnce(() => page([]))
      .mockImplementationOnce(() => Promise.reject(apiError('unavailable', 503)))
      .mockImplementation(() => page());
    const store = create();
    store.start('project-1', WAITING);
    await vi.advanceTimersByTimeAsync(0);
    await vi.advanceTimersByTimeAsync(2_000);
    expect(store.pollError()?.status).toBe(503);
    expect(store.run()?.current_evidence_revision_id).toBeNull();

    show(false);
    await vi.advanceTimersByTimeAsync(60_000);
    show(true);
    await vi.advanceTimersByTimeAsync(0);
    expect(store.reports()).toEqual([REPORT]);
    expect(store.run()?.current_evidence_revision_id).toBe('evidence-1');
  });

  it('forgets that older reports were loaded once a newer one changes the list', async () => {
    const older = { ...REPORT, report_id: 'rep-0' };
    const newer = { ...REPORT, report_id: 'rep-2' };
    getRun = vi.fn(() => Promise.resolve(SETTLED));
    listReports = vi
      .fn()
      .mockImplementationOnce(() => Promise.resolve({ items: [REPORT], next_cursor: '1' }))
      .mockImplementationOnce(() => page([older]))
      .mockImplementation(() => page([newer, REPORT]));
    const store = create();
    store.start('project-1', SETTLED);
    await vi.advanceTimersByTimeAsync(0);
    await store.loadMoreReports();
    expect(store.olderLoaded()).toBe(true);

    await vi.advanceTimersByTimeAsync(2_000);
    expect(store.reports().map((report) => report.report_id)).toContain('rep-2');
    expect(store.olderLoaded()).toBe(false);
  });
});
