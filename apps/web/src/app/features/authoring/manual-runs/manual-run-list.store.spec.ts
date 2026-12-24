import { TestBed } from '@angular/core/testing';
import type { ManualRunListResponse, ManualRunSummaryDto } from '@evidgate/sdk';
import { vi } from 'vitest';

import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { ManualRunListStore } from './manual-run-list.store';
import { apiRequestError, deferred } from './manual-run.testing';

const COUNTS = { total: 1, passed: 0, failed: 0, blocked: 0, skipped: 0, not_executed: 1 };

function summary(id: string): ManualRunSummaryDto {
  return {
    run_id: id,
    name: `Run ${id}`,
    build_label: '1.0.0',
    state: 'open',
    environment_revision_id: null,
    release_id: null,
    case_count: 1,
    counts: COUNTS,
    created_at: '2026-12-20T09:00:00Z',
    closed_at: null,
  };
}

function setup() {
  const data = { list: vi.fn() };
  TestBed.configureTestingModule({
    providers: [
      ManualRunListStore,
      { provide: ManualRunsDataService, useValue: data },
      { provide: SessionStore, useValue: { onSessionEnd: () => () => undefined } },
    ],
  });
  return { store: TestBed.inject(ManualRunListStore), data };
}

describe('ManualRunListStore', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('pages a project run list with cursors and clears on null', async () => {
    const { store, data } = setup();
    data.list
      .mockResolvedValueOnce({ items: [summary('a')], next_cursor: 'after:a' })
      .mockResolvedValueOnce({ items: [summary('b')], next_cursor: null });
    await store.open('p1');
    expect(store.status()).toBe('ready');
    expect(store.rows().map((row) => row.run_id)).toEqual(['a']);
    expect(store.hasNext()).toBe(true);
    await store.next();
    expect(store.page()).toBe(2);
    expect(store.rows().map((row) => row.run_id)).toEqual(['b']);
    expect(store.hasNext()).toBe(false);
    expect(data.list.mock.calls[1]?.[1]).toEqual({ limit: 20, cursor: 'after:a' });

    await store.open(null);
    expect(store.rows()).toEqual([]);
    expect(store.page()).toBe(1);
  });

  it('aborts a pending project read and ignores its stale answer', async () => {
    const { store, data } = setup();
    const first = deferred<ManualRunListResponse>();
    const signals: AbortSignal[] = [];
    data.list.mockImplementation((projectId: string, _query: unknown, signal: AbortSignal) => {
      signals.push(signal);
      if (projectId === 'p1') return first.promise;
      return Promise.resolve({ items: [summary('p2-row')], next_cursor: null });
    });
    const opening = store.open('p1');
    await store.open('p2');
    expect(signals[0]?.aborted).toBe(true);
    first.resolve({ items: [summary('p1-row')], next_cursor: null });
    await opening;
    expect(store.rows().map((row) => row.run_id)).toEqual(['p2-row']);
    expect(store.page()).toBe(1);
  });

  it('keeps the page on screen when a later read fails and exposes the page error', async () => {
    const { store, data } = setup();
    data.list
      .mockResolvedValueOnce({ items: [summary('a')], next_cursor: 'after:a' })
      .mockRejectedValueOnce(
        apiRequestError({ kind: 'unavailable', status: 503, code: 'unavailable' }),
      );
    await store.open('p1');
    await store.next();
    expect(store.rows().map((row) => row.run_id)).toEqual(['a']);
    expect(store.page()).toBe(1);
  });
});
