import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { ManualRunCaseDto, ManualRunDetailDto, ManualResultDto } from '@evidgate/sdk';
import { vi } from 'vitest';

import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { ManualRunFilesStore } from './manual-run-files.store';
import { ManualRunStore } from './manual-run.store';

/** The TS lib here predates Promise.withResolvers. */
function deferred<T>() {
  const box: {
    resolve: (value: T | PromiseLike<T>) => void;
    reject: (reason?: unknown) => void;
  } = {
    resolve: () => undefined,
    reject: () => undefined,
  };
  const promise = new Promise<T>((resolve, reject) => {
    box.resolve = resolve;
    box.reject = reject;
  });
  return {
    promise,
    resolve: (value: T | PromiseLike<T>) => box.resolve(value),
    reject: (reason?: unknown) => box.reject(reason),
  };
}

const COUNTS = {
  total: 1,
  passed: 0,
  failed: 0,
  blocked: 0,
  skipped: 0,
  not_executed: 1,
};

function row(position: number, latestResult: ManualResultDto | null = null): ManualRunCaseDto {
  return {
    run_case_id: `rc-${position}`,
    manual_test_case_id: `mtc-${position}`,
    authoring_version_id: 'av1',
    version_no: 1,
    position,
    content: { title: `Case ${position}`, steps: { steps: [] } },
    latest_result: latestResult,
  };
}

function rows(from: number, to: number): ManualRunCaseDto[] {
  return Array.from({ length: to - from + 1 }, (_, index) => row(from + index));
}

function detail(
  cases: ManualRunCaseDto[],
  options: {
    nextCursor?: string | null;
    caseCount?: number;
    state?: 'open' | 'closed';
    closedAt?: string | null;
  } = {},
): ManualRunDetailDto {
  const caseCount = options.caseCount ?? cases.length;
  return {
    run_id: 'r1',
    project_id: 'p1',
    name: 'Sprint 12',
    build_label: '1.4.0',
    state: options.state ?? 'open',
    environment_revision_id: null,
    release_id: null,
    case_count: caseCount,
    counts: { ...COUNTS, total: caseCount, not_executed: caseCount },
    created_at: '2026-12-20T09:00:00Z',
    closed_at: options.closedAt ?? null,
    manual_evidence_revision_id: null,
    content_hash: null,
    cases,
    next_cursor: options.nextCursor ?? null,
  };
}

function result(status: ManualResultDto['status'], note: string | null = null): ManualResultDto {
  return {
    result_id: 'res-1',
    run_case_id: 'rc-1',
    status,
    note,
    executed_by: 'user-1',
    executed_at: '2026-12-20T10:00:00Z',
    sequence: 1,
    files: [],
  };
}

function apiError(extra: Partial<ApiError>): ApiRequestError {
  return new ApiRequestError({
    kind: 'unexpected',
    status: 500,
    code: 'failed',
    message: 'Failed',
    requestId: null,
    retryable: false,
    details: [],
    retryAfterSeconds: null,
    ...extra,
  });
}

function setup() {
  const data = {
    get: vi.fn(),
    record: vi.fn(),
    bind: vi.fn(),
    requestUpload: vi.fn(),
    send: vi.fn(),
    complete: vi.fn(),
    getArtifactDownloadUrl: vi.fn(),
  };
  const releases = {
    get: vi.fn().mockResolvedValue({ name: 'Release 1', state: 'active' as const }),
  };
  const session = {
    has: () => true,
    onSessionEnd: () => () => undefined,
  };
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      ManualRunStore,
      ManualRunFilesStore,
      { provide: ManualRunsDataService, useValue: data },
      { provide: ReleasesDataService, useValue: releases },
      { provide: SessionStore, useValue: session },
    ],
  });
  const store = TestBed.inject(ManualRunStore);
  return { store, data, releases };
}

describe('ManualRunStore', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('loads 500 cases in exactly 4 requests and renders one 50-row rail window', async () => {
    const { store, data } = setup();
    const pages: Record<string, { rows: ManualRunCaseDto[]; next: string | null }> = {
      none: { rows: rows(1, 50), next: 'c2' },
      c2: { rows: rows(51, 250), next: 'c3' },
      c3: { rows: rows(251, 450), next: 'c4' },
      c4: { rows: rows(451, 500), next: null },
    };
    data.get.mockImplementation((_runId: string, query: { cursor?: string; limit?: number }) => {
      const page = pages[query.cursor ?? 'none'];
      if (page === undefined) return Promise.resolve(detail([], { caseCount: 500 }));
      return Promise.resolve(detail(page.rows, { nextCursor: page.next, caseCount: 500 }));
    });

    await store.open('r1', 'p1', 1);
    await vi.waitFor(() => expect(store.allLoaded()).toBe(true));

    expect(data.get.mock.calls.map((call: readonly unknown[]) => call[1])).toEqual([
      { limit: 50 },
      { cursor: 'c2', limit: 200 },
      { cursor: 'c3', limit: 200 },
      { cursor: 'c4', limit: 200 },
    ]);
    expect(Object.keys(store.cases())).toHaveLength(500);
    expect(store.total()).toBe(500);
    expect(store.railRows()).toHaveLength(50);
    expect(store.railRows()[0]?.position).toBe(1);
  });

  it('shows a run of another project as unknown, with no follow-up read', async () => {
    const { store, data, releases } = setup();
    data.get.mockResolvedValue({
      ...detail([row(1)], { nextCursor: 'c2', caseCount: 60 }),
      release_id: 'rel-1',
    });

    await store.open('r1', 'p2', 1);

    expect(store.status()).toBe('error');
    expect(store.loadError()?.kind).toBe('not_found');
    expect(store.header()).toBeNull();
    expect(store.cases()).toEqual({});
    expect(data.get).toHaveBeenCalledTimes(1);
    expect(releases.get).not.toHaveBeenCalled();
  });

  it('hides the run when a header re-read answers for another project', async () => {
    const { store, data } = setup();
    data.get.mockResolvedValueOnce(detail([row(1)]));
    await store.open('r1', 'p1', 1);
    data.get.mockResolvedValue({ ...detail([row(1)]), project_id: 'p2' });

    await store.refreshCase();

    expect(store.status()).toBe('error');
    expect(store.header()).toBeNull();
  });

  it('ignores a stale answer of an earlier run and aborts its read', async () => {
    const { store, data } = setup();
    const first = deferred<ManualRunDetailDto>();
    const signals: AbortSignal[] = [];
    data.get.mockImplementation((runId: string, _query: unknown, signal: AbortSignal) => {
      signals.push(signal);
      if (runId === 'r1') return first.promise;
      return Promise.resolve({
        ...detail([row(1)], { caseCount: 1 }),
        run_id: 'r2',
        name: 'Run 2',
      });
    });

    const openingFirst = store.open('r1', 'p1', 1);
    await store.open('r2', 'p1', 1);
    expect(signals[0]?.aborted).toBe(true);
    first.resolve({ ...detail([row(1)], { caseCount: 1 }), name: 'Run 1' });
    await openingFirst;

    expect(store.runId()).toBe('r2');
    expect(store.header()?.name).toBe('Run 2');
    expect(store.activeCase()?.case.title).toBe('Case 1');
  });

  it('sends one request for a double press and applies the saved result on 2xx', async () => {
    const { store, data } = setup();
    data.get.mockResolvedValue(detail([row(1)]));
    const pending = deferred<ManualResultDto>();
    data.record.mockReturnValue(pending.promise);
    await store.open('r1', 'p1', 1);

    store.setNote('looks right');
    store.record('passed');
    store.record('failed');

    expect(data.record).toHaveBeenCalledTimes(1);
    expect(store.announcement()).toEqual({ kind: 'still-saving' });
    expect(store.activeDraft()?.intent?.state).toBe('sending');

    pending.resolve(result('passed', 'looks right'));
    await vi.waitFor(() => expect(store.activeCase()?.latestResult?.status).toBe('passed'));

    expect(store.counts().passed).toBe(1);
    expect(store.counts().not_executed).toBe(0);
    expect(store.activeDraft()).toEqual({ note: '', files: [], intent: null });
    expect(store.dirty()).toBe(false);
  });

  it('retries an unknown outcome with the same key and body, then saves it', async () => {
    const { store, data } = setup();
    data.get.mockResolvedValue(detail([row(1)]));
    data.record
      .mockRejectedValueOnce(
        apiError({ kind: 'network', status: 0, code: 'network', retryable: true }),
      )
      .mockResolvedValueOnce(result('failed'));
    await store.open('r1', 'p1', 1);

    store.setNote('fails here');
    store.record('failed');
    await vi.waitFor(() => expect(store.activeDraft()?.intent?.state).toBe('unknown'));
    expect(store.announcement()).toEqual({ kind: 'unknown' });
    expect(store.activeCase()?.latestResult).toBeNull();

    store.setNote('cannot edit while unknown');
    expect(store.activeDraft()?.note).toBe('fails here');

    store.retry();
    await vi.waitFor(() => expect(store.activeCase()?.latestResult?.status).toBe('failed'));

    expect(data.record).toHaveBeenCalledTimes(2);
    const first = data.record.mock.calls[0];
    const second = data.record.mock.calls[1];
    expect(second?.[2]).toBe(first?.[2]);
    expect(second?.[1]).toEqual(first?.[1]);
    expect(first?.[1]).toEqual({ run_case_id: 'rc-1', status: 'failed', note: 'fails here' });
    expect(store.activeDraft()?.note).toBe('');
  });

  it('keeps the draft on a definitive refusal and nothing is shown saved', async () => {
    const { store, data } = setup();
    data.get.mockResolvedValue(detail([row(1)]));
    data.record
      .mockRejectedValueOnce(apiError({ kind: 'validation', status: 422, code: 'request_invalid' }))
      .mockResolvedValueOnce(result('passed'));
    await store.open('r1', 'p1', 1);

    store.setNote('keep me');
    store.record('passed');
    await vi.waitFor(() => expect(store.activeDraft()?.intent?.state).toBe('refused'));
    expect(store.announcement()).toEqual({ kind: 'refused' });

    expect(store.activeCase()?.latestResult).toBeNull();
    expect(store.counts()).toEqual(COUNTS);
    expect(store.activeDraft()?.note).toBe('keep me');

    store.record('passed');
    await vi.waitFor(() => expect(store.activeCase()?.latestResult?.status).toBe('passed'));
    expect(data.record).toHaveBeenCalledTimes(2);
    expect(data.record.mock.calls[1]?.[2]).not.toBe(data.record.mock.calls[0]?.[2]);
  });

  it('keeps the note and chosen status on a concurrent close (409) and turns closed', async () => {
    const { store, data } = setup();
    data.get.mockResolvedValueOnce(detail([row(1)])).mockResolvedValue(
      detail([row(1)], {
        state: 'closed',
        closedAt: '2026-12-20T11:00:00Z',
      }),
    );
    data.record.mockRejectedValue(
      apiError({ kind: 'conflict', status: 409, code: 'manual_run_closed' }),
    );
    await store.open('r1', 'p1', 1);

    store.setNote('still mine');
    store.record('passed');
    await vi.waitFor(() => expect(store.header()?.state).toBe('closed'));

    expect(store.closedByOther()).toBe(true);
    expect(store.readOnlyReason()).toBe('closed');
    expect(store.header()?.closedAt).toBe('2026-12-20T11:00:00Z');
    expect(store.drafts().get('rc-1')).toEqual(expect.objectContaining({ note: 'still mine' }));
    expect(store.unsent()).toEqual([
      expect.objectContaining({ title: 'Case 1', status: 'passed', note: 'still mine' }),
    ]);

    store.record('failed');
    expect(data.record).toHaveBeenCalledTimes(1);
  });

  it('ignores a case press while a file is still blocking the result', async () => {
    const { store, data } = setup();
    data.get.mockResolvedValue(detail([row(1)]));
    await store.open('r1', 'p1', 1);

    store.files.add('rc-1', [
      new File([new Uint8Array([1, 2])], 'note.txt', { type: 'text/plain' }),
    ]);
    expect(store.recordBlocked()).toEqual({ kind: 'files', count: 1 });
    store.record('passed');
    expect(data.record).not.toHaveBeenCalled();
  });

  it('refuses a bind rejected with 404 without losing access, and allows another bind', async () => {
    const { store, data } = setup();
    data.get.mockResolvedValue(detail([row(1)]));
    data.bind
      .mockRejectedValueOnce(apiError({ kind: 'not_found', status: 404, code: 'not_found' }))
      .mockResolvedValueOnce({ run_id: 'r1', release_id: 'rel-1' });
    await store.open('r1', 'p1', 1);

    const refused = await store.bind('rel-1');
    expect(refused).toEqual(expect.objectContaining({ kind: 'refused' }));
    expect(store.lost()).toBe(false);
    expect(store.readOnlyReason()).toBeNull();

    const bound = await store.bind('rel-1');
    expect(bound).toEqual({ kind: 'bound', releaseId: 'rel-1' });
    expect(store.header()?.releaseId).toBe('rel-1');
  });

  it('keeps each case frozen request: recording case B leaves case A same-key retry intact', async () => {
    const { store, data } = setup();
    data.get.mockResolvedValue(detail([row(1), row(2)]));
    const base = (body: { run_case_id: string; status: ManualResultDto['status'] }) => ({
      ...result(body.status),
      run_case_id: body.run_case_id,
    });
    data.record
      .mockRejectedValueOnce(apiError({ kind: 'network', status: 0, code: 'network' }))
      .mockImplementation(
        (_runId: string, body: { run_case_id: string; status: ManualResultDto['status'] }) =>
          Promise.resolve(base(body)),
      );
    await store.open('r1', 'p1', 1);

    store.setNote('A note');
    store.record('passed');
    await vi.waitFor(() => expect(store.draftStates()['rc-1']?.intent?.state).toBe('unknown'));

    store.select(2);
    store.setNote('B note');
    store.record('failed');
    await vi.waitFor(() => expect(store.cases()[2]?.latestResult?.status).toBe('failed'));
    expect(store.draftStates()['rc-2']?.intent ?? null).toBeNull();

    store.select(1);
    store.retry();
    await vi.waitFor(() => expect(store.cases()[1]?.latestResult?.status).toBe('passed'));

    expect(data.record).toHaveBeenCalledTimes(3);
    const first = data.record.mock.calls[0];
    const second = data.record.mock.calls[1];
    const third = data.record.mock.calls[2];
    expect(second?.[1]).toEqual(expect.objectContaining({ run_case_id: 'rc-2', note: 'B note' }));
    expect(second?.[2]).not.toBe(first?.[2]);
    expect(third?.[1]).toEqual(first?.[1]);
    expect(third?.[2]).toBe(first?.[2]);
    expect(store.draftStates()['rc-1']?.intent ?? null).toBeNull();
  });

  it('re-reads on a refused idempotency conflict and clears the refusal after the read', async () => {
    const { store, data } = setup();
    data.get.mockResolvedValue(detail([row(1)]));
    data.record.mockRejectedValueOnce(
      apiError({ kind: 'idempotency_conflict', status: 409, code: 'idempotency_conflict' }),
    );
    await store.open('r1', 'p1', 1);

    store.record('passed');
    await vi.waitFor(() => expect(store.activeDraft()?.intent?.state).toBe('refused'));
    expect(store.activeDraft()?.intent?.error?.code).toBe('idempotency_conflict');

    await vi.waitFor(() => expect(data.get.mock.calls.length).toBeGreaterThanOrEqual(2));
    const before = data.get.mock.calls.length;
    await store.reread();

    expect(data.get).toHaveBeenCalledTimes(before + 1);
    expect(store.activeDraft()?.intent).toBeNull();
  });

  it('drops a slow refresh answer that lands after a newer saved result', async () => {
    const { store, data } = setup();
    const slow = deferred<ManualRunDetailDto>();
    data.get
      .mockResolvedValueOnce(detail([row(1)]))
      .mockReturnValueOnce(slow.promise)
      .mockResolvedValue({
        ...detail([row(1, result('passed'))]),
        counts: { ...COUNTS, total: 1, passed: 1, not_executed: 0 },
      });
    data.record.mockResolvedValue(result('passed'));
    await store.open('r1', 'p1', 1);

    const refreshing = store.refreshCase();
    await vi.waitFor(() => expect(data.get).toHaveBeenCalledTimes(2));
    store.record('passed');
    await vi.waitFor(() => expect(store.activeCase()?.latestResult?.status).toBe('passed'));
    expect(store.counts().passed).toBe(1);

    slow.resolve(detail([row(1)]));
    await refreshing;

    expect(store.activeCase()?.latestResult?.status).toBe('passed');
    expect(store.counts().passed).toBe(1);
    expect(store.header()?.counts.passed).toBe(1);
  });

  it('never says someone else closed the run when an upload echoes this own close', async () => {
    const { store, data } = setup();
    data.get
      .mockResolvedValueOnce(detail([row(1)]))
      .mockResolvedValue(detail([row(1)], { state: 'closed', closedAt: '2026-12-20T11:00:00Z' }));
    const pending = deferred<never>();
    data.requestUpload.mockReturnValue(pending.promise);
    await store.open('r1', 'p1', 1);

    store.files.add('rc-1', [
      new File([new Uint8Array([1, 2, 3])], 'shot.png', { type: 'image/png' }),
    ]);
    await vi.waitFor(() => expect(data.requestUpload).toHaveBeenCalled());
    store.onClosed({
      run_id: 'r1',
      manual_evidence_revision_id: 'rev-1',
      release_id: 'rel-1',
      content_hash: 'hash-1',
      case_count: 1,
      without_result_count: 1,
    });
    pending.reject(apiError({ kind: 'conflict', status: 409, code: 'manual_run_closed' }));

    await vi.waitFor(() => expect(store.files.files('rc-1')[0]?.phase).toBe('unavailable'));
    expect(store.header()?.state).toBe('closed');
    expect(store.closedByOther()).toBe(false);
    expect(store.announcement()).toEqual({ kind: 'closed' });
    expect(store.readOnlyReason()).toBe('closed');
  });
});
