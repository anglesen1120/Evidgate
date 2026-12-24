import { TestBed } from '@angular/core/testing';
import type { ManualRunOutcomeSummaryDto } from '@evidgate/sdk';
import { vi } from 'vitest';

import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { ManualRunSummaryStore } from './manual-run-summary.store';
import { apiRequestError, deferred } from './manual-run.testing';

const COUNTS = { total: 3, passed: 1, failed: 0, blocked: 0, skipped: 0, not_executed: 2 };

function summary(id: string): ManualRunOutcomeSummaryDto {
  return {
    manual_run_id: id,
    state: 'open',
    counts: COUNTS,
    features: [],
    requirements: [],
  };
}

function setup() {
  const data = { summary: vi.fn() };
  TestBed.configureTestingModule({
    providers: [
      ManualRunSummaryStore,
      { provide: ManualRunsDataService, useValue: data },
      { provide: SessionStore, useValue: { onSessionEnd: () => () => undefined } },
    ],
  });
  return { store: TestBed.inject(ManualRunSummaryStore), data };
}

describe('ManualRunSummaryStore', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('loads totals and ignores a stale answer after switching runs', async () => {
    const { store, data } = setup();
    const first = deferred<ManualRunOutcomeSummaryDto>();
    data.summary.mockImplementation((runId: string) =>
      runId === 'r1' ? first.promise : Promise.resolve(summary('r2')),
    );
    const loadingFirst = store.load('r1');
    await store.load('r2');
    first.resolve(summary('r1'));
    await loadingFirst;
    expect(store.summary()?.manual_run_id).toBe('r2');
    expect(store.status()).toBe('ready');
    expect(store.counts()).toEqual(COUNTS);
  });

  it('keeps the last summary marked stale when a refresh fails', async () => {
    const { store, data } = setup();
    data.summary
      .mockResolvedValueOnce(summary('r1'))
      .mockRejectedValueOnce(
        apiRequestError({ kind: 'unavailable', status: 503, code: 'unavailable' }),
      );
    await store.load('r1');
    await store.refresh();
    expect(store.summary()?.manual_run_id).toBe('r1');
    expect(store.stale()).toBe(true);
    expect(store.error()?.code).toBe('unavailable');
    expect(store.status()).toBe('ready');
  });

  it('resets for null run id', async () => {
    const { store, data } = setup();
    data.summary.mockResolvedValue(summary('r1'));
    await store.load('r1');
    await store.load(null);
    expect(store.summary()).toBeNull();
    expect(store.status()).toBe('idle');
  });
});
