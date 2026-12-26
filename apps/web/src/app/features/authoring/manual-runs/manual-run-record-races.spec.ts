import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { ManualRunCaseDto, ManualRunDetailDto, ManualResultDto } from '@evidgate/sdk';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { ManualRunFilesStore } from './manual-run-files.store';
import { ManualRunStore } from './manual-run.store';
import { apiRequestError, deferred } from './manual-run.testing';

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

function detail(cases: ManualRunCaseDto[]): ManualRunDetailDto {
  const caseCount = cases.length;
  return {
    run_id: 'r1',
    project_id: 'p1',
    name: 'Sprint 12',
    build_label: '1.4.0',
    state: 'open',
    environment_revision_id: null,
    release_id: null,
    case_count: caseCount,
    counts: { ...COUNTS, total: caseCount, not_executed: caseCount },
    created_at: '2026-12-20T09:00:00Z',
    closed_at: null,
    manual_evidence_revision_id: null,
    content_hash: null,
    cases,
    next_cursor: null,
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
  return { store, data };
}

describe('ManualRunStore record races', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('keeps the retry of a press made while a re-read was running', async () => {
    const { store, data } = setup();
    const reading = deferred<ManualRunDetailDto>();
    data.record
      .mockRejectedValueOnce(
        apiRequestError({
          kind: 'idempotency_conflict',
          status: 409,
          code: 'idempotency_conflict',
        }),
      )
      .mockRejectedValueOnce(apiRequestError({ kind: 'unavailable', status: 503 }))
      .mockResolvedValueOnce(result('failed'));
    data.get.mockResolvedValueOnce(detail([row(1)]));
    await store.open('r1', 'p1', 1);
    data.get.mockReturnValue(reading.promise);
    store.record('passed');
    await vi.waitFor(() => expect(store.activeDraft()?.intent?.state).toBe('refused'));

    const rereading = store.reread();
    store.record('failed');
    await vi.waitFor(() => expect(store.activeDraft()?.intent?.state).toBe('unknown'));
    const key: unknown = data.record.mock.calls[1]?.[2];

    reading.resolve(detail([row(1)]));
    await rereading;

    expect(store.activeDraft()?.intent?.state).toBe('unknown');
    store.retry();
    await vi.waitFor(() => expect(store.activeCase()?.latestResult?.status).toBe('failed'));
    expect(data.record).toHaveBeenCalledTimes(3);
    expect(data.record.mock.calls[2]?.[2]).toBe(key);
  });

  it('re-reads a pending re-read after another case is saved', async () => {
    const { store, data } = setup();
    const reading = deferred<ManualRunDetailDto>();
    const saved = { ...result('failed'), run_case_id: 'rc-2' };
    data.get
      .mockResolvedValueOnce(detail([row(1), row(2)]))
      .mockReturnValueOnce(reading.promise)
      .mockResolvedValue({
        ...detail([row(1, result('passed')), row(2, saved)]),
        counts: { ...COUNTS, total: 2, passed: 1, failed: 1, not_executed: 0 },
      });
    data.record
      .mockRejectedValueOnce(
        apiRequestError({ kind: 'unavailable', status: 503, code: 'unavailable' }),
      )
      .mockResolvedValueOnce(saved);
    await store.open('r1', 'p1', 1);

    store.record('passed');
    await vi.waitFor(() => expect(store.activeDraft()?.intent?.state).toBe('unknown'));
    const rereading = store.reread();
    await vi.waitFor(() => expect(data.get).toHaveBeenCalledTimes(2));

    store.select(2);
    store.record('failed');
    await vi.waitFor(() => expect(store.cases()[2]?.latestResult?.status).toBe('failed'));

    reading.resolve(detail([row(1), row(2)]));
    await rereading;

    expect(data.get).toHaveBeenCalledTimes(3);
    expect(store.cases()[1]?.latestResult?.status).toBe('passed');
    expect(store.draftStates()['rc-1']?.intent ?? null).toBeNull();
  });

  it('re-reads a pending refresh after another case is saved', async () => {
    const { store, data } = setup();
    const slow = deferred<ManualRunDetailDto>();
    const saved = { ...result('failed'), run_case_id: 'rc-2' };
    data.get
      .mockResolvedValueOnce(detail([row(1), row(2)]))
      .mockReturnValueOnce(slow.promise)
      .mockResolvedValue({
        ...detail([row(1, result('passed')), row(2, saved)]),
        counts: { ...COUNTS, total: 2, passed: 1, failed: 1, not_executed: 0 },
      });
    data.record.mockResolvedValueOnce(saved);
    await store.open('r1', 'p1', 1);

    const refreshing = store.refreshCase();
    await vi.waitFor(() => expect(data.get).toHaveBeenCalledTimes(2));
    store.select(2);
    store.record('failed');
    await vi.waitFor(() => expect(store.cases()[2]?.latestResult?.status).toBe('failed'));

    slow.resolve(detail([row(1), row(2)]));
    await refreshing;

    expect(data.get).toHaveBeenCalledTimes(3);
    expect(store.cases()[1]?.latestResult?.status).toBe('passed');
    expect(store.counts().passed).toBe(1);
  });
});
