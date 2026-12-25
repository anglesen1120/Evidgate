import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { ReleasePage, ReleaseSummary } from '@evidgate/sdk';

import {
  ReleasesDataService,
  type ReleaseListQuery,
} from '../../../core/data/releases-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { RELEASE_LIST_PAGE_SIZE, ReleaseListStore } from './release-list.store';

function summary(id: string, patch: Partial<ReleaseSummary> = {}): ReleaseSummary {
  return {
    release_id: id,
    name: `Release ${id}`,
    state: 'active',
    created_at: '2026-12-01T00:00:00Z',
    component_count: 2,
    decision_status: 'aggregated',
    decision: 'PASS',
    completeness: 'complete',
    ...patch,
  };
}

function refusal(kind: ApiError['kind'], status: number, patch: Partial<ApiError> = {}) {
  return new ApiRequestError({
    kind,
    status,
    code: kind,
    message: 'Refused.',
    requestId: null,
    retryable: false,
    details: [],
    retryAfterSeconds: null,
    ...patch,
  });
}

// `Promise.withResolvers` is ES2024 and this project's lib is ES2022.
function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((yes, no) => {
    resolve = yes;
    reject = no;
  });
  return { promise, resolve, reject };
}

describe('ReleaseListStore', () => {
  const list = vi.fn<(projectId: string, query?: ReleaseListQuery) => Promise<ReleasePage>>();

  function store(): InstanceType<typeof ReleaseListStore> {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        ReleaseListStore,
        { provide: ReleasesDataService, useValue: { list } },
      ],
    });
    return TestBed.inject(ReleaseListStore);
  }

  beforeEach(() => list.mockReset());
  afterEach(() => TestBed.resetTestingModule());

  it('loads page 1 with the fixed page size and maps each row aggregate', async () => {
    list.mockResolvedValue({
      items: [
        summary('r1'),
        summary('r2', { decision: 'FAIL', state: 'draft' }),
        summary('r3', { decision_status: 'pending', decision: null, completeness: null }),
        summary('r4', { decision_status: null, decision: null, completeness: null }),
      ],
      next_cursor: null,
    });
    const s = store();
    expect(s.status()).toBe('idle');
    await s.init('p-1');
    expect(list).toHaveBeenCalledExactlyOnceWith('p-1', { limit: RELEASE_LIST_PAGE_SIZE });
    expect(s.status()).toBe('ready');
    expect(s.page()).toBe(1);
    expect(s.hasNext()).toBe(false);
    expect(s.hasPrevious()).toBe(false);
    expect(s.rows().map((r) => r.aggregate.kind)).toEqual([
      'stored',
      'stored',
      'pending',
      'withheld',
    ]);
    expect(s.rows()[0]?.aggregate).toMatchObject({ passing: true, contradicted: false });
  });

  it('pages forward and back with the cursors the server issued', async () => {
    list
      .mockResolvedValueOnce({ items: [summary('a')], next_cursor: 'c2' })
      .mockResolvedValueOnce({ items: [summary('b')], next_cursor: 'c3' })
      .mockResolvedValueOnce({ items: [summary('a')], next_cursor: 'c2' });
    const s = store();
    await s.init('p-1');
    expect(s.hasNext()).toBe(true);
    await s.next();
    expect(list).toHaveBeenLastCalledWith('p-1', { limit: RELEASE_LIST_PAGE_SIZE, cursor: 'c2' });
    expect(s.page()).toBe(2);
    expect(s.hasPrevious()).toBe(true);
    expect(s.rows().map((r) => r.releaseId)).toEqual(['b']);
    await s.previous();
    expect(list).toHaveBeenLastCalledWith('p-1', { limit: RELEASE_LIST_PAGE_SIZE });
    expect(s.page()).toBe(1);
    expect(s.rows().map((r) => r.releaseId)).toEqual(['a']);
  });

  it('drops a stale page answer when the list is re-initialised', async () => {
    const first = deferred<ReleasePage>();
    const second = deferred<ReleasePage>();
    list.mockReturnValueOnce(first.promise).mockReturnValueOnce(second.promise);
    const s = store();
    const loadA = s.init('p-a');
    const loadB = s.init('p-b');
    second.resolve({ items: [summary('b')], next_cursor: null });
    await loadB;
    first.resolve({ items: [summary('a')], next_cursor: null });
    await loadA;
    expect(s.rows().map((r) => r.releaseId)).toEqual(['b']);
    expect(s.status()).toBe('ready');
  });

  it('states a 403 first-load refusal and keeps the rows empty', async () => {
    list.mockRejectedValueOnce(refusal('forbidden', 403));
    const s = store();
    await s.init('p-1');
    expect(s.status()).toBe('error');
    expect(s.loadError()?.kind).toBe('forbidden');
    expect(s.rows()).toEqual([]);
  });

  it('states 429 and 503 with the server retry-after and request id on a page read', async () => {
    for (const [kind, status, code] of [
      ['rate_limited', 429, 'rate_limited'],
      ['unavailable', 503, 'dependency_unavailable'],
    ] as const) {
      TestBed.resetTestingModule();
      list
        .mockResolvedValueOnce({ items: [summary('a')], next_cursor: 'c2' })
        .mockRejectedValueOnce(
          refusal(kind, status, { code, retryAfterSeconds: 30, requestId: 'req-page' }),
        );
      const s = store();
      await s.init('p-1');
      await s.next();
      expect(s.status()).toBe('ready');
      expect(s.page()).toBe(1);
      expect(s.rows().map((r) => r.releaseId)).toEqual(['a']);
      expect(s.pagingError()).toMatchObject({
        status,
        code,
        retryAfterSeconds: 30,
        requestId: 'req-page',
      });
    }
  });

  it('retries the page that failed and surfaces a 404 project refusal on first load', async () => {
    list
      .mockResolvedValueOnce({ items: [summary('a')], next_cursor: 'c2' })
      .mockRejectedValueOnce(refusal('not_found', 404))
      .mockResolvedValueOnce({ items: [summary('b')], next_cursor: null });
    const s = store();
    await s.init('p-1');
    await s.next();
    expect(s.page()).toBe(1);
    await s.retry();
    expect(list).toHaveBeenLastCalledWith('p-1', { limit: RELEASE_LIST_PAGE_SIZE, cursor: 'c2' });
    expect(s.page()).toBe(2);
    expect(s.rows().map((r) => r.releaseId)).toEqual(['b']);
    expect(s.pagingError()).toBeNull();
  });
});
