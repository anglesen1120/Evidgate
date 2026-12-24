import { TestBed } from '@angular/core/testing';
import type { ManualRunCreatedDto } from '@evidgate/sdk';
import { vi } from 'vitest';

import { AuthoringReadsService } from '../../../core/data/authoring-reads.service';
import { ManualRunsDataService } from '../../../core/data/manual-runs-data.service';
import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { ManualRunCreateStore } from './manual-run-create.store';
import { apiRequestError, deferred } from './manual-run.testing';

const CREATED: ManualRunCreatedDto = {
  run_id: 'r1',
  state: 'open',
  cases: [
    { run_case_id: 'rc1', manual_test_case_id: 'm1', authoring_version_id: 'av1', position: 1 },
  ],
  excluded: { retired: 1, not_approved: 2 },
};

function setup() {
  const data = { create: vi.fn(), getEnvironmentRevision: vi.fn() };
  const reads = { listManualCases: vi.fn(), listTree: vi.fn() };
  TestBed.configureTestingModule({
    providers: [
      ManualRunCreateStore,
      { provide: ManualRunsDataService, useValue: data },
      { provide: ReleasesDataService, useValue: { get: vi.fn() } },
      { provide: RequirementsDataService, useValue: { getRequirement: vi.fn() } },
      { provide: AuthoringReadsService, useValue: reads },
      { provide: SessionStore, useValue: { onSessionEnd: () => () => undefined } },
    ],
  });
  const store = TestBed.inject(ManualRunCreateStore);
  store.open('p1');
  store.patch({ name: 'Sprint 12', buildLabel: '1.4.0', mode: 'cases' });
  store.toggleCase('c1', true);
  return { store, data, reads };
}

describe('ManualRunCreateStore', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('refuses an invalid draft locally with no request and keeps the draft', async () => {
    const { store, data } = setup();
    store.patch({ name: '   ' });
    await expect(store.submit({ caseIds: ['c1'] })).resolves.toBeNull();
    expect(data.create).not.toHaveBeenCalled();
    expect(store.fieldErrors().name).toBe('required');
    expect(store.draft().buildLabel).toBe('1.4.0');
  });

  it('sends one request for a double press and returns the created run on 201', async () => {
    const { store, data } = setup();
    const pending = deferred<ManualRunCreatedDto>();
    data.create.mockReturnValue(pending.promise);
    const first = store.submit({ caseIds: ['c1'] });
    const second = await store.submit({ caseIds: ['c1'] });
    expect(second).toBeNull();
    expect(data.create).toHaveBeenCalledTimes(1);
    pending.resolve(CREATED);
    await expect(first).resolves.toEqual({
      runId: 'r1',
      caseCount: 1,
      excluded: { retired: 1, not_approved: 2 },
      state: 'open',
      cases: [{ runCaseId: 'rc1', position: 1 }],
    });
    expect(data.create.mock.calls[0]?.[1]).toMatchObject({
      name: 'Sprint 12',
      build_label: '1.4.0',
      selection: { case_ids: ['c1'] },
    });
  });

  it('retries an unknown outcome with the same key and body', async () => {
    const { store, data } = setup();
    data.create
      .mockRejectedValueOnce(
        apiRequestError({ kind: 'timeout', status: 0, code: 'request_timeout', retryable: true }),
      )
      .mockResolvedValueOnce(CREATED);
    await expect(store.submit({ caseIds: ['c1'] })).resolves.toBeNull();
    expect(store.submitState()).toBe('unknown');
    await expect(store.submit({ caseIds: ['c1'] })).resolves.toMatchObject({ runId: 'r1' });
    expect(data.create).toHaveBeenCalledTimes(2);
    expect(data.create.mock.calls[1]?.[2]).toBe(data.create.mock.calls[0]?.[2]);
    expect(data.create.mock.calls[1]?.[1]).toEqual(data.create.mock.calls[0]?.[1]);
  });

  it('ignores form edits while a create is in flight, so Retry resends the same key and body', async () => {
    const { store, data } = setup();
    const pending = deferred<ManualRunCreatedDto>();
    data.create
      .mockReturnValueOnce(pending.promise)
      .mockRejectedValueOnce(
        apiRequestError({ kind: 'timeout', status: 0, code: 'request_timeout', retryable: true }),
      )
      .mockResolvedValueOnce(CREATED);
    const first = store.submit({ caseIds: ['c1'] });
    expect(store.busy()).toBe(true);
    store.patch({ name: 'Changed', buildLabel: '9.9.9', mode: 'feature_node' });
    store.toggleCase('c2', true);
    store.clearCases();
    store.selectionChanged();
    expect(store.draft()).toMatchObject({ name: 'Sprint 12', buildLabel: '1.4.0', mode: 'cases' });
    pending.reject(
      apiRequestError({ kind: 'timeout', status: 0, code: 'request_timeout', retryable: true }),
    );
    await expect(first).resolves.toBeNull();
    expect(store.submitState()).toBe('unknown');
    await expect(store.submit({ caseIds: ['c1'] })).resolves.toBeNull();
    await expect(store.submit({ caseIds: ['c1'] })).resolves.toMatchObject({ runId: 'r1' });
    expect(data.create.mock.calls[2]?.[2]).toBe(data.create.mock.calls[0]?.[2]);
    expect(data.create.mock.calls[2]?.[1]).toEqual(data.create.mock.calls[0]?.[1]);
  });

  it('does not append the old query rows when Load more is pressed during the search pause', async () => {
    vi.useFakeTimers();
    try {
      const { store, reads } = setup();
      const row = (id: string) => ({
        case_id: id,
        code: id,
        title: id,
        priority: 'high' as const,
      });
      reads.listManualCases
        .mockResolvedValueOnce({ items: [row('c1')], next_cursor: 'cur-1' })
        .mockResolvedValueOnce({ items: [row('c9')], next_cursor: null });
      await store.loadCases();
      expect(store.caseHasMore()).toBe(true);
      store.setQuery('checkout');
      await store.loadMore();
      expect(reads.listManualCases).toHaveBeenCalledTimes(1);
      await vi.advanceTimersByTimeAsync(300);
      expect(reads.listManualCases).toHaveBeenCalledTimes(2);
      expect(reads.listManualCases.mock.calls[1]?.[1]).toMatchObject({ q: 'checkout' });
      expect(reads.listManualCases.mock.calls[1]?.[1]).not.toHaveProperty('cursor');
      expect(store.caseItems().map((item) => item.case_id)).toEqual(['c9']);
      expect(store.caseHasMore()).toBe(false);
    } finally {
      vi.useRealTimers();
    }
  });

  it('keeps the draft and mints a new key after a definitive refusal', async () => {
    const { store, data } = setup();
    data.create
      .mockRejectedValueOnce(
        apiRequestError({ kind: 'validation', status: 422, code: 'request_invalid' }),
      )
      .mockResolvedValueOnce(CREATED);
    await expect(store.submit({ caseIds: ['c1'] })).resolves.toBeNull();
    expect(store.failure()).toEqual(expect.objectContaining({ kind: 'refused', place: 'form' }));
    expect(store.draft().name).toBe('Sprint 12');
    expect(store.selectedCaseIds()).toEqual(['c1']);
    await expect(store.submit({ caseIds: ['c1'] })).resolves.toMatchObject({ runId: 'r1' });
    expect(data.create.mock.calls[1]?.[2]).not.toBe(data.create.mock.calls[0]?.[2]);
  });
});
