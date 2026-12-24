import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { ManualRunCloseDto, ManualRunOutcomeSummaryDto } from '@evidgate/sdk';
import { vi } from 'vitest';

import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { ManualRunCloseStore } from './manual-run-close.store';
import { ManualRunsRoute } from './manual-runs-route';
import { apiRequestError, deferred } from './manual-run.testing';

const COUNTS = { total: 2, passed: 1, failed: 0, blocked: 0, skipped: 0, not_executed: 1 };
const SUMMARY: ManualRunOutcomeSummaryDto = {
  manual_run_id: 'r1',
  state: 'open',
  counts: COUNTS,
  features: [],
  requirements: [],
};
const RECEIPT: ManualRunCloseDto = {
  run_id: 'r1',
  manual_evidence_revision_id: 'ev1',
  release_id: null,
  content_hash: 'sha256:' + 'a'.repeat(64),
  case_count: 2,
  without_result_count: 1,
};

function setup() {
  const data = { summary: vi.fn(), close: vi.fn() };
  const runId = signal<string | null>('r1');
  TestBed.configureTestingModule({
    providers: [
      ManualRunCloseStore,
      { provide: ManualRunsDataService, useValue: data },
      { provide: ManualRunsRoute, useValue: { manualRunId: runId } },
      { provide: SessionStore, useValue: { onSessionEnd: () => () => undefined } },
    ],
  });
  return { store: TestBed.inject(ManualRunCloseStore), data, runId };
}

describe('ManualRunCloseStore', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('loads fresh counts and allows confirm only after a ready read', async () => {
    const { store, data } = setup();
    const pending = deferred<ManualRunOutcomeSummaryDto>();
    data.summary.mockReturnValue(pending.promise);
    expect(store.canConfirm()).toBe(false);
    const loading = store.loadCounts();
    expect(store.countsStatus()).toBe('loading');
    expect(store.canConfirm()).toBe(false);
    pending.resolve(SUMMARY);
    await loading;
    expect(store.countsStatus()).toBe('ready');
    expect(store.canConfirm()).toBe(true);
  });

  it('reads counts, confirms once while sending and returns the receipt', async () => {
    const { store, data } = setup();
    data.summary.mockResolvedValue(SUMMARY);
    await store.loadCounts();
    expect(store.countsStatus()).toBe('ready');
    expect(store.counts()).toEqual(COUNTS);
    expect(store.canConfirm()).toBe(true);

    const pending = deferred<ManualRunCloseDto>();
    data.close.mockReturnValue(pending.promise);
    const first = store.confirm();
    const second = await store.confirm();
    expect(second).toBeNull();
    expect(data.close).toHaveBeenCalledTimes(1);
    pending.resolve(RECEIPT);
    await expect(first).resolves.toEqual(RECEIPT);
    expect(store.state()).toBe('idle');
  });

  it('keeps the key across an unknown outcome and reuses it on retry', async () => {
    const { store, data } = setup();
    data.close
      .mockRejectedValueOnce(
        apiRequestError({ kind: 'network', status: 0, code: 'network', retryable: true }),
      )
      .mockResolvedValueOnce(RECEIPT);
    await expect(store.confirm()).resolves.toBeNull();
    expect(store.state()).toBe('unknown');
    await expect(store.confirm()).resolves.toEqual(RECEIPT);
    expect(data.close.mock.calls[0]?.[1]).toBe(data.close.mock.calls[1]?.[1]);
    expect(store.state()).toBe('idle');
  });

  it('settles the key on a definitive refusal so the next confirm is a new intent', async () => {
    const { store, data } = setup();
    data.close
      .mockRejectedValueOnce(
        apiRequestError({ kind: 'validation', status: 422, code: 'request_invalid' }),
      )
      .mockResolvedValueOnce(RECEIPT);
    await expect(store.confirm()).resolves.toBeNull();
    expect(store.state()).toBe('refused');
    expect(store.failure()?.code).toBe('request_invalid');
    await expect(store.confirm()).resolves.toEqual(RECEIPT);
    expect(data.close.mock.calls[1]?.[1]).not.toBe(data.close.mock.calls[0]?.[1]);
  });

  it('shows a failed counts read with confirm disabled', async () => {
    const { store, data } = setup();
    data.summary.mockRejectedValue(
      apiRequestError({ kind: 'unavailable', status: 503, code: 'unavailable' }),
    );
    await store.loadCounts();
    expect(store.countsStatus()).toBe('error');
    expect(store.countsError()?.code).toBe('unavailable');
    expect(store.canConfirm()).toBe(false);
  });
});
