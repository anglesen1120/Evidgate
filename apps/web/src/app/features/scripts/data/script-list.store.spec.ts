import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { ProjectTestabilityDto } from '@evidgate/sdk';

import {
  GeneratedScriptsDataService,
  type GeneratedScriptsQuery,
} from '../../../core/data/generated-scripts-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import type { ScriptListFilters, ScriptListItem } from './script-model';
import { NO_FILTERS, SCRIPT_LIST_PAGE_SIZE, type ScriptListPlace } from './script-model';
import { ScriptListStore } from './script-list.store';

function item(id: string, patch: Partial<ScriptListItem> = {}): ScriptListItem {
  return {
    script_id: id,
    manual_case: { id: '018f0000-0000-7000-8000-00000000c001', code: 'AUTH-001', version_no: 1 },
    environment_key: 'staging',
    state: 'draft',
    bound_count: 2,
    unbound_count: 0,
    not_applicable_count: 0,
    lint_state: 'passed',
    revision_state: 'none',
    created_at: '2026-12-01T00:00:00Z',
    stability: { signal: 'no_evidence' },
    ...patch,
  };
}

const TESTABILITY: ProjectTestabilityDto = {
  score: 75,
  formula_version: 1,
  evidence_counts: {
    bound: 3,
    not_applicable: 0,
    unbound: 1,
    cases: 1,
    cases_without_element_steps: 0,
  },
};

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

const FLAKY: ScriptListFilters = { state: 'flaky', caseId: null, revisionState: null };

describe('ScriptListStore', () => {
  const list =
    vi.fn<
      (
        projectId: string,
        query: GeneratedScriptsQuery,
        signal?: AbortSignal,
      ) => Promise<{ items: ScriptListItem[]; next_cursor?: string | null }>
    >();
  const testability =
    vi.fn<(projectId: string, signal?: AbortSignal) => Promise<ProjectTestabilityDto>>();

  function store(): InstanceType<typeof ScriptListStore> {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        ScriptListStore,
        { provide: GeneratedScriptsDataService, useValue: { list, testability } },
      ],
    });
    return TestBed.inject(ScriptListStore);
  }

  beforeEach(() => {
    list.mockReset();
    testability.mockReset();
    testability.mockResolvedValue(TESTABILITY);
  });
  afterEach(() => TestBed.resetTestingModule());

  it('loads page 1 with the fixed page size and reads testability beside it', async () => {
    list.mockResolvedValue({ items: [item('s-1')], next_cursor: 'c2' });
    const s = store();
    await s.open('p-1', NO_FILTERS);
    expect(list).toHaveBeenCalledWith(
      'p-1',
      { limit: SCRIPT_LIST_PAGE_SIZE },
      expect.any(AbortSignal),
    );
    expect(testability).toHaveBeenCalledWith('p-1', expect.any(AbortSignal));
    expect(s.status()).toBe('ready');
    expect(s.rows().map((r) => r.script_id)).toEqual(['s-1']);
    expect(s.testability()).toEqual(TESTABILITY);
    expect(s.testabilityStatus()).toBe('ready');
    expect(s.hasNext()).toBe(true);
    expect(s.hasPrevious()).toBe(false);
    expect(s.filtered()).toBe(false);
    expect(s.empty()).toBe(false);
  });

  it('sends every set filter and reports a filtered empty page', async () => {
    list.mockResolvedValue({ items: [], next_cursor: null });
    const s = store();
    await s.open('p-1', {
      state: 'flaky',
      caseId: '018f0000-0000-7000-8000-00000000c001',
      revisionState: 'approved',
    });
    expect(list).toHaveBeenCalledWith(
      'p-1',
      {
        limit: SCRIPT_LIST_PAGE_SIZE,
        state: 'flaky',
        case: '018f0000-0000-7000-8000-00000000c001',
        revision_state: 'approved',
      },
      expect.any(AbortSignal),
    );
    expect(s.filtered()).toBe(true);
    expect(s.empty()).toBe(true);
  });

  it('drops a stale list answer when another filter set is opened', async () => {
    const first = deferred<{ items: ScriptListItem[] }>();
    const second = deferred<{ items: ScriptListItem[] }>();
    list.mockReturnValueOnce(first.promise).mockReturnValueOnce(second.promise);
    const s = store();
    const loadA = s.open('p-1', NO_FILTERS);
    const loadB = s.open('p-1', FLAKY);
    second.resolve({ items: [item('b')] });
    await loadB;
    first.resolve({ items: [item('a')] });
    await loadA;
    expect(s.rows().map((r) => r.script_id)).toEqual(['b']);
    expect(s.filters()).toEqual(FLAKY);
    expect(s.status()).toBe('ready');
  });

  it('pages forward with the served cursor and back with the stored one', async () => {
    list
      .mockResolvedValueOnce({ items: [item('a')], next_cursor: 'c2' })
      .mockResolvedValueOnce({ items: [item('b')], next_cursor: null })
      .mockResolvedValueOnce({ items: [item('a')], next_cursor: 'c2' });
    const s = store();
    await s.open('p-1', NO_FILTERS);
    await s.next();
    expect(list).toHaveBeenLastCalledWith(
      'p-1',
      { limit: SCRIPT_LIST_PAGE_SIZE, cursor: 'c2' },
      expect.any(AbortSignal),
    );
    expect(s.page()).toBe(2);
    expect(s.rows().map((r) => r.script_id)).toEqual(['b']);
    expect(s.hasPrevious()).toBe(true);
    await s.previous();
    expect(list).toHaveBeenLastCalledWith(
      'p-1',
      { limit: SCRIPT_LIST_PAGE_SIZE },
      expect.any(AbortSignal),
    );
    expect(s.page()).toBe(1);
    expect(s.rows().map((r) => r.script_id)).toEqual(['a']);
  });

  it('resets to page 1 when the filters change', async () => {
    list
      .mockResolvedValueOnce({ items: [item('a')], next_cursor: 'c2' })
      .mockResolvedValueOnce({ items: [item('b')], next_cursor: null })
      .mockResolvedValueOnce({ items: [item('c')], next_cursor: null });
    const s = store();
    await s.open('p-1', NO_FILTERS);
    await s.next();
    expect(s.page()).toBe(2);
    await s.open('p-1', FLAKY);
    expect(s.page()).toBe(1);
    expect(s.cursors()).toEqual([null]);
    expect(s.rows().map((r) => r.script_id)).toEqual(['c']);
    expect(list).toHaveBeenLastCalledWith(
      'p-1',
      { limit: SCRIPT_LIST_PAGE_SIZE, state: 'flaky' },
      expect.any(AbortSignal),
    );
  });

  it('resizes the page and returns to page 1', async () => {
    list
      .mockResolvedValueOnce({ items: [item('a')], next_cursor: 'c2' })
      .mockResolvedValueOnce({ items: [item('b')], next_cursor: null })
      .mockResolvedValueOnce({ items: [item('wide')], next_cursor: null });
    const s = store();
    await s.open('p-1', NO_FILTERS);
    await s.next();
    await s.setPageSize(50);
    expect(s.page()).toBe(1);
    expect(s.pageSize()).toBe(50);
    expect(list).toHaveBeenLastCalledWith('p-1', { limit: 50 }, expect.any(AbortSignal));
    expect(s.rows().map((r) => r.script_id)).toEqual(['wide']);
    await s.setPageSize(500);
    expect(s.pageSize()).toBe(50);
  });

  it('keeps the rows on screen when a page read fails and retries that page', async () => {
    list
      .mockResolvedValueOnce({ items: [item('a')], next_cursor: 'c2' })
      .mockRejectedValueOnce(
        refusal('unavailable', 503, { retryable: true, retryAfterSeconds: 30 }),
      )
      .mockResolvedValueOnce({ items: [item('b')], next_cursor: null });
    const s = store();
    await s.open('p-1', NO_FILTERS);
    await s.next();
    expect(s.status()).toBe('ready');
    expect(s.page()).toBe(1);
    expect(s.rows().map((r) => r.script_id)).toEqual(['a']);
    expect(s.pagingError()).toMatchObject({ kind: 'unavailable', retryAfterSeconds: 30 });
    await s.retry();
    expect(s.page()).toBe(2);
    expect(s.rows().map((r) => r.script_id)).toEqual(['b']);
    expect(s.pagingError()).toBeNull();
  });

  it('states a first-load refusal and clears it on retry', async () => {
    list.mockRejectedValueOnce(refusal('forbidden', 403)).mockResolvedValueOnce({ items: [] });
    const s = store();
    await s.open('p-1', NO_FILTERS);
    expect(s.status()).toBe('error');
    expect(s.loadError()?.kind).toBe('forbidden');
    await s.retry();
    expect(s.status()).toBe('ready');
    expect(s.loadError()).toBeNull();
  });

  it('states the failure when a refresh follows a failed first load', async () => {
    list.mockRejectedValue(refusal('unavailable', 503));
    const s = store();
    await s.open('p-1', NO_FILTERS);
    await s.refresh();
    expect(s.status()).toBe('error');
    expect(s.loadError()?.status).toBe(503);
  });

  it('flags a repeated next cursor and disables Next', async () => {
    list
      .mockResolvedValueOnce({ items: [item('a')], next_cursor: 'c2' })
      .mockResolvedValueOnce({ items: [item('b')], next_cursor: 'c2' });
    const s = store();
    await s.open('p-1', NO_FILTERS);
    await s.next();
    expect(s.repeatedCursor()).toBe(true);
    expect(s.hasNext()).toBe(false);
    await s.next();
    expect(list).toHaveBeenCalledTimes(2);
  });

  it('refreshes the current page keeping rows visible when the re-read fails', async () => {
    list
      .mockResolvedValueOnce({ items: [item('a')], next_cursor: 'c2' })
      .mockResolvedValueOnce({ items: [item('b')], next_cursor: null })
      .mockResolvedValueOnce({ items: [item('b2')], next_cursor: null })
      .mockRejectedValueOnce(refusal('not_found', 404));
    const s = store();
    await s.open('p-1', NO_FILTERS);
    await s.next();
    await s.refresh();
    expect(list).toHaveBeenLastCalledWith(
      'p-1',
      { limit: SCRIPT_LIST_PAGE_SIZE, cursor: 'c2' },
      expect.any(AbortSignal),
    );
    expect(s.rows().map((r) => r.script_id)).toEqual(['b2']);
    await s.refresh();
    expect(s.rows().map((r) => r.script_id)).toEqual(['b2']);
    expect(s.pagingError()?.kind).toBe('not_found');
  });

  it('resumes a page place and reports it back', async () => {
    list.mockResolvedValue({ items: [item('b')], next_cursor: null });
    const s = store();
    const place: ScriptListPlace = {
      projectId: 'p-1',
      page: 2,
      pageSize: 50,
      cursors: [null, 'c2'],
    };
    await s.open('p-1', NO_FILTERS, place);
    expect(list).toHaveBeenCalledWith('p-1', { limit: 50, cursor: 'c2' }, expect.any(AbortSignal));
    expect(s.page()).toBe(2);
    expect(s.place()).toEqual(place);
  });

  it('confirms zero testability and reloads it on request', async () => {
    const fresh: ProjectTestabilityDto = { ...TESTABILITY, score: 0 };
    testability.mockRejectedValueOnce(refusal('unavailable', 503)).mockResolvedValueOnce(fresh);
    list.mockResolvedValue({ items: [], next_cursor: null });
    const s = store();
    await s.open('p-1', NO_FILTERS);
    expect(s.testabilityStatus()).toBe('error');
    expect(s.testabilityError()?.kind).toBe('unavailable');
    expect(s.testability()).toBeNull();
    await s.reloadTestability();
    expect(s.testabilityStatus()).toBe('ready');
    expect(s.testability()).toEqual(fresh);
    expect(s.status()).toBe('ready');
  });

  it('aborts in-flight reads on dispose', async () => {
    const pending = deferred<{ items: ScriptListItem[] }>();
    const signals: AbortSignal[] = [];
    list.mockImplementation((_project, _query, signal) => {
      if (signal !== undefined) signals.push(signal);
      return pending.promise;
    });
    const s = store();
    const opening = s.open('p-1', NO_FILTERS);
    s.dispose();
    expect(signals[0]?.aborted).toBe(true);
    pending.resolve({ items: [item('late')] });
    await opening;
    expect(s.rows()).toEqual([]);
    expect(s.status()).toBe('loading');
  });
});
