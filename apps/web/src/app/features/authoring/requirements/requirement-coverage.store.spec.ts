import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { RequirementCoverageCaseDto, RequirementCoverageResponse } from '@evidgate/sdk';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequirementCoverageStore, COVERAGE_UNKNOWN_RESULT } from './requirement-coverage.store';
import { RequirementEditorStore } from './requirement-editor.store';
import {
  RequirementsDataService,
  type RequirementHead,
} from '../../../core/data/requirements-data.service';
import { RequirementsRoute } from './requirements-route';
import {
  failure,
  fakeRoute,
  headOf,
  NARROW_ALLOWED,
  RequirementsSpecHost,
} from './requirements.testing';

function caseRow(code: string): RequirementCoverageCaseDto {
  return {
    case_id: 'case-' + code,
    code,
    title: 'Case ' + code,
    state: 'approved',
    checklist_item_id: 'item-1',
    link_path: 'via_item',
    automated_case_ids: [],
    result_availability: 'not_executed',
    latest_result: null,
  };
}

const RECORDED = {
  result_availability: 'recorded',
  latest_result: { status: 'failed', executed_at: '2026-12-20T09:30:00Z', manual_run_id: 'run-1' },
} as const;
const COUNTS = { total: 2, passed: 0, failed: 1, blocked: 0, skipped: 0, not_executed: 1 };

function coverage(extra: Partial<RequirementCoverageResponse> = {}): RequirementCoverageResponse {
  return {
    requirement_id: 'r1',
    head_version_id: 'v2',
    head_version_no: 2,
    linked_case_count: 2,
    approved_case_count: 2,
    link_count: 2,
    stale_link_count: 1,
    reviewed_stale_link_count: 0,
    result_source_available: true,
    result_counts: COUNTS,
    targets: [
      {
        link_id: 'l1',
        version_id: 'v2',
        version_no: 2,
        checklist_item_id: 'item-1',
        manual_test_case_id: null,
        stale: false,
      },
      {
        link_id: 'l2',
        version_id: 'v1',
        version_no: 1,
        checklist_item_id: null,
        manual_test_case_id: 'case-TC-2',
        stale: true,
      },
    ],
    targets_truncated: false,
    cases: [caseRow('TC-1'), caseRow('TC-2')],
    next_code: null,
    ...extra,
  };
}

/** Pending promise whose settlement the spec controls; the TS lib here predates Promise.withResolvers. */
function deferredMock() {
  let resolve!: (value: unknown) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<unknown>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

describe('RequirementCoverageStore', () => {
  const route = fakeRoute();
  const editor = {
    base: signal<RequirementHead | undefined>(undefined),
    removed: signal(false),
    dirty: signal(false),
    head: { reload: vi.fn() },
  };
  const getRequirementCoverage = vi.fn();
  const createRequirementLink = vi.fn();
  const deleteRequirementLink = vi.fn();
  const relinkRequirementLink = vi.fn();
  const dismissRequirementLink = vi.fn();
  beforeEach(() => {
    route.scope.set({ orgId: 'o1', projectId: 'p1' });
    route.requirementId.set('r1');
    route.mode.set('selected');
    route.panel.set('coverage');
    route.canWrite.set(true);
    editor.base.set(headOf());
    editor.removed.set(false);
    editor.dirty.set(false);
    editor.head.reload.mockReset();
    getRequirementCoverage.mockReset().mockResolvedValue(coverage());
    createRequirementLink.mockReset().mockResolvedValue({ link_id: 'l3', changed: true });
    deleteRequirementLink.mockReset().mockResolvedValue(undefined);
    relinkRequirementLink.mockReset().mockResolvedValue({ link_id: 'l2', changed: true });
    dismissRequirementLink.mockReset().mockResolvedValue({ link_id: 'l2', changed: true });
    TestBed.configureTestingModule({
      imports: [RequirementsSpecHost],
      providers: [
        provideZonelessChangeDetection(),
        RequirementCoverageStore,
        { provide: RequirementsRoute, useValue: route },
        { provide: RequirementEditorStore, useValue: editor },
        { provide: NarrowMutationPolicy, useValue: NARROW_ALLOWED },
        {
          provide: RequirementsDataService,
          useValue: {
            getRequirementCoverage,
            createRequirementLink,
            deleteRequirementLink,
            relinkRequirementLink,
            dismissRequirementLink,
          },
        },
      ],
    });
  });
  afterEach(() => TestBed.resetTestingModule());

  async function mount() {
    const fixture = TestBed.createComponent(RequirementsSpecHost);
    const store = TestBed.inject(RequirementCoverageStore);
    await fixture.whenStable();
    return { fixture, store };
  }

  it('reads nothing while the editor or history panel is shown', async () => {
    route.panel.set('history');
    const { store } = await mount();
    expect(getRequirementCoverage).not.toHaveBeenCalled();
    expect(store.status()).toBe('idle');
  });

  it('reads the first page of cases and shows the counts it was given', async () => {
    const { store } = await mount();
    expect(getRequirementCoverage).toHaveBeenCalledWith(
      'p1',
      'r1',
      { limit: 20 },
      expect.any(AbortSignal),
    );
    expect(store.status()).toBe('ready');
    expect(store.view()?.linked_case_count).toBe(2);
    expect(store.cases()).toHaveLength(2);
    expect(store.refused()).toBe(false);
  });

  it('accepts recorded and not executed cases from closed manual runs', async () => {
    getRequirementCoverage.mockResolvedValue(
      coverage({ cases: [{ ...caseRow('TC-1'), ...RECORDED }, caseRow('TC-2')] }),
    );
    const { store } = await mount();
    expect(store.refused()).toBe(false);
    expect(store.view()?.result_counts).toEqual(COUNTS);
    expect(store.cases()).toHaveLength(2);
  });

  const unknownCase = (extra: object) => ({ cases: [{ ...caseRow('TC-9'), ...extra }] });
  it.each<[string, object]>([
    ['no result source', { result_source_available: false }],
    ['missing counts', { result_counts: undefined }],
    ['a missing count', { result_counts: { ...COUNTS, blocked: undefined } }],
    ['a count that is not a number', { result_counts: { ...COUNTS, passed: '1' } }],
    ['an unknown availability', unknownCase({ result_availability: 'unavailable' })],
    ['a recorded case without a result', unknownCase({ result_availability: 'recorded' })],
    ['a not executed case with a result', unknownCase({ latest_result: RECORDED.latest_result })],
    [
      'an unknown status',
      unknownCase({ ...RECORDED, latest_result: { ...RECORDED.latest_result, status: 'flaky' } }),
    ],
  ])('refuses the whole response with %s', async (_, extra) => {
    getRequirementCoverage.mockResolvedValue({ ...coverage(), ...extra });
    const { store } = await mount();
    expect(store.refused()).toBe(true);
    expect(store.view()).toBeUndefined();
    expect(store.cases()).toEqual([]);
    expect(store.readStale()).toBe(false);
    expect(store.status()).toBe('error');
    expect(store.error()?.code).toBe(COVERAGE_UNKNOWN_RESULT);
  });

  it('keeps the last accepted coverage when a refresh fails, and says it may be stale', async () => {
    const { fixture, store } = await mount();
    expect(store.view()?.link_count).toBe(2);
    getRequirementCoverage.mockRejectedValue(failure('unavailable'));
    store.reload();
    await fixture.whenStable();
    expect(store.view()?.link_count).toBe(2);
    expect(store.readStale()).toBe(true);
    expect(store.status()).toBe('ready');
  });

  it('drops the coverage of the previous requirement when another is opened', async () => {
    const { store } = await mount();
    expect(store.view()?.requirement_id).toBe('r1');
    getRequirementCoverage.mockImplementation(() => new Promise(() => undefined));
    route.requirementId.set('r2');
    TestBed.tick();
    expect(store.view()).toBeUndefined();
    expect(store.status()).toBe('loading');
  });

  it('can show only the stale links without another request', async () => {
    const { store } = await mount();
    getRequirementCoverage.mockClear();
    store.setStaleOnly(true);
    expect(store.targets().map((entry) => entry.link_id)).toEqual(['l2']);
    store.setStaleOnly(false);
    expect(store.targets()).toHaveLength(2);
    expect(getRequirementCoverage).not.toHaveBeenCalled();
  });

  it('pages cases by the code it was given and walks back to the first page', async () => {
    getRequirementCoverage.mockResolvedValueOnce(coverage({ next_code: 'TC-2' }));
    const { fixture, store } = await mount();
    expect(store.hasNextCases()).toBe(true);
    expect(store.hasPreviousCases()).toBe(false);
    getRequirementCoverage.mockResolvedValue(coverage({ cases: [caseRow('TC-3')] }));
    store.nextCases();
    await fixture.whenStable();
    expect(getRequirementCoverage).toHaveBeenLastCalledWith(
      'p1',
      'r1',
      { limit: 20, after_code: 'TC-2' },
      expect.any(AbortSignal),
    );
    expect(store.hasPreviousCases()).toBe(true);
    store.previousCases();
    await fixture.whenStable();
    expect(getRequirementCoverage).toHaveBeenLastCalledWith(
      'p1',
      'r1',
      { limit: 20 },
      expect.any(AbortSignal),
    );
    expect(store.hasPreviousCases()).toBe(false);
  });

  it('links exactly one target at the version the visitor saw, then reads coverage again', async () => {
    const { fixture, store } = await mount();
    expect(await store.link({}, 'v2')).toBe(false);
    expect(await store.link({ checklistItemId: 'i', manualTestCaseId: 'c' }, 'v2')).toBe(false);
    expect(createRequirementLink).not.toHaveBeenCalled();
    expect(await store.link({ checklistItemId: 'item-2' }, 'v2')).toBe(true);
    const [project, id, body, key] = createRequirementLink.mock.calls[0] as unknown[];
    expect([project, id]).toEqual(['p1', 'r1']);
    expect(body).toEqual({ expected_version_id: 'v2', checklist_item_id: 'item-2' });
    expect(typeof key).toBe('string');
    await fixture.whenStable();
    expect(getRequirementCoverage).toHaveBeenCalledTimes(2);
  });

  it('reads coverage and shows the refusal when the pinned version moved (412)', async () => {
    const { fixture, store } = await mount();
    createRequirementLink.mockRejectedValueOnce(failure('precondition_failed'));
    expect(await store.link({ manualTestCaseId: 'case-1' }, 'v1')).toBe(false);
    expect(store.linkFailure()?.kind).toBe('precondition_failed');
    await fixture.whenStable();
    expect(getRequirementCoverage).toHaveBeenCalledTimes(2);
  });

  it('reuses the Idempotency-Key only for an identical retry after a retryable failure', async () => {
    const { store } = await mount();
    createRequirementLink.mockRejectedValueOnce(failure('unavailable'));
    await store.link({ checklistItemId: 'item-2' }, 'v2');
    await store.link({ checklistItemId: 'item-2' }, 'v2');
    await store.link({ checklistItemId: 'item-3' }, 'v2');
    const keys = createRequirementLink.mock.calls.map((call) => (call as unknown[])[3]);
    expect(keys[0]).toBe(keys[1]);
    expect(keys[2]).not.toBe(keys[1]);
  });

  it('unlinks one link and reads coverage again', async () => {
    const { fixture, store } = await mount();
    expect(await store.unlink('l2')).toBe(true);
    expect(deleteRequirementLink.mock.calls[0]?.slice(0, 3)).toEqual(['p1', 'r1', 'l2']);
    await fixture.whenStable();
    expect(getRequirementCoverage).toHaveBeenCalledTimes(2);
  });

  it('offers no link or unlink without the write grant or on a removed requirement', async () => {
    const { store } = await mount();
    route.canWrite.set(false);
    expect(store.canLink()).toBe(false);
    expect(await store.link({ checklistItemId: 'item-2' }, 'v2')).toBe(false);
    route.canWrite.set(true);
    editor.removed.set(true);
    expect(await store.unlink('l1')).toBe(false);
    expect(createRequirementLink).not.toHaveBeenCalled();
    expect(deleteRequirementLink).not.toHaveBeenCalled();
  });

  it('resets the case cursor, stale filter and link failure when another requirement opens', async () => {
    getRequirementCoverage.mockResolvedValueOnce(coverage({ next_code: 'TC-2' }));
    const { fixture, store } = await mount();
    getRequirementCoverage.mockResolvedValue(coverage({ cases: [caseRow('TC-3')] }));
    store.nextCases();
    await fixture.whenStable();
    store.setStaleOnly(true);
    createRequirementLink.mockRejectedValueOnce(failure('validation'));
    await store.link({ checklistItemId: 'item-2' }, 'v2');
    expect(store.afterCode()).toBe('TC-2');
    expect(store.staleOnly()).toBe(true);
    expect(store.linkFailure()?.kind).toBe('validation');
    getRequirementCoverage.mockClear();
    getRequirementCoverage.mockResolvedValue(coverage({ requirement_id: 'r2' }));
    route.requirementId.set('r2');
    await fixture.whenStable();
    expect(getRequirementCoverage).toHaveBeenCalledWith(
      'p1',
      'r2',
      { limit: 20 },
      expect.any(AbortSignal),
    );
    expect(store.afterCode()).toBeNull();
    expect(store.hasPreviousCases()).toBe(false);
    expect(store.staleOnly()).toBe(false);
    expect(store.linkFailure()).toBeNull();
    expect(store.unlinkFailure()).toBeNull();
  });

  it('keeps an unlink failure apart from the Add link failure', async () => {
    const { store } = await mount();
    deleteRequirementLink.mockRejectedValueOnce(failure('not_found'));
    expect(await store.unlink('l2')).toBe(false);
    expect(store.unlinkFailure()?.kind).toBe('not_found');
    expect(store.linkFailure()).toBeNull();
    createRequirementLink.mockRejectedValueOnce(failure('validation'));
    expect(await store.link({ checklistItemId: 'item-2' }, 'v2')).toBe(false);
    expect(store.linkFailure()?.kind).toBe('validation');
    expect(store.unlinkFailure()?.kind).toBe('not_found');
    store.dismissLinkFailure();
    expect(store.linkFailure()).toBeNull();
    expect(store.unlinkFailure()?.kind).toBe('not_found');
    deleteRequirementLink.mockRejectedValueOnce(failure('unavailable'));
    expect(await store.unlink('l1')).toBe(false);
    expect(store.unlinkFailure()?.kind).toBe('unavailable');
    expect(store.linkFailure()).toBeNull();
  });

  it('does not put a late link failure on another requirement', async () => {
    const deferred = deferredMock();
    createRequirementLink.mockImplementationOnce(() => deferred.promise);
    const { fixture, store } = await mount();
    const pending = store.link({ checklistItemId: 'item-2' }, 'v2');
    getRequirementCoverage.mockResolvedValue(coverage({ requirement_id: 'r2' }));
    route.requirementId.set('r2');
    await fixture.whenStable();
    deferred.reject(failure('precondition_failed'));
    expect(await pending).toBe(false);
    expect(store.linkFailure()).toBeNull();
    expect(store.unlinkFailure()).toBeNull();
    expect(store.linkBusy()).toBe(false);
  });

  it('re-reads the head as well as coverage when a link refused with 412', async () => {
    const { fixture, store } = await mount();
    createRequirementLink.mockRejectedValueOnce(failure('precondition_failed'));
    expect(await store.link({ manualTestCaseId: 'case-1' }, 'v1')).toBe(false);
    expect(editor.head.reload).toHaveBeenCalledTimes(1);
    await fixture.whenStable();
    expect(getRequirementCoverage).toHaveBeenCalledTimes(2);
  });

  it('requires a review after a link 412 until the current version is marked reviewed', async () => {
    const { store } = await mount();
    createRequirementLink.mockRejectedValueOnce(failure('precondition_failed'));
    expect(await store.link({ manualTestCaseId: 'case-1' }, 'v1')).toBe(false);
    expect(store.reviewRequired()).toBe(true);
    store.dismissLinkFailure();
    expect(store.reviewRequired()).toBe(true);
    store.markReviewed();
    expect(store.reviewRequired()).toBe(false);
  });

  it('keeps the review requirement with its requirement across a switch and back', async () => {
    const { fixture, store } = await mount();
    createRequirementLink.mockRejectedValueOnce(failure('precondition_failed'));
    await store.link({ manualTestCaseId: 'case-1' }, 'v1', 1);
    expect(store.reviewRequired()).toBe(true);
    route.requirementId.set('r2');
    await fixture.whenStable();
    expect(store.reviewRequired()).toBe(false);
    expect(store.refusedVersionNo()).toBeNull();
    route.requirementId.set('r1');
    await fixture.whenStable();
    expect(store.reviewRequired()).toBe(true);
    expect(store.refusedVersionNo()).toBe(1);
    store.markReviewed();
    expect(store.reviewRequired()).toBe(false);
  });

  it('remembers a 412 that arrives after the visitor left that requirement', async () => {
    const deferred = deferredMock();
    createRequirementLink.mockImplementationOnce(() => deferred.promise);
    const { fixture, store } = await mount();
    const pending = store.link({ checklistItemId: 'item-2' }, 'v2', 2);
    route.requirementId.set('r2');
    await fixture.whenStable();
    deferred.reject(failure('precondition_failed'));
    await pending;
    expect(store.reviewRequired()).toBe(false);
    route.requirementId.set('r1');
    await fixture.whenStable();
    expect(store.reviewRequired()).toBe(true);
  });

  it('relinks with the pinned and seen versions, then reads coverage again', async () => {
    const { fixture, store } = await mount();
    expect(await store.relink('l2', 'v1', 'v2')).toBe(true);
    const [project, id, link, body, key] = relinkRequirementLink.mock.calls[0] as unknown[];
    expect([project, id, link]).toEqual(['p1', 'r1', 'l2']);
    expect(body).toEqual({ pinned_version_id: 'v1', expected_version_id: 'v2' });
    expect(typeof key).toBe('string');
    await fixture.whenStable();
    expect(getRequirementCoverage).toHaveBeenCalledTimes(2);
  });

  it('re-reads after a moved (412, 409) or missing link, not after a plain refusal', async () => {
    const { fixture, store } = await mount();
    for (const kind of ['precondition_failed', 'conflict', 'not_found'] as const) {
      dismissRequirementLink.mockRejectedValueOnce(failure(kind));
      getRequirementCoverage.mockClear();
      expect(await store.dismiss('l2', 'v1', 'v2', 'Wording only.')).toBe(false);
      expect(store.staleFailure()?.kind).toBe(kind);
      await fixture.whenStable();
      expect(getRequirementCoverage).toHaveBeenCalledTimes(1);
    }
    expect(editor.head.reload).toHaveBeenCalledTimes(1);
    dismissRequirementLink.mockRejectedValueOnce(failure('validation'));
    getRequirementCoverage.mockClear();
    await store.dismiss('l2', 'v1', 'v2', 'Wording only.');
    await fixture.whenStable();
    expect(getRequirementCoverage).not.toHaveBeenCalled();
    store.dismissStaleFailure();
    expect(store.staleFailure()).toBeNull();
  });

  it('neither relinks nor dismisses without the write grant', async () => {
    const { store } = await mount();
    route.canWrite.set(false);
    expect(await store.relink('l2', 'v1', 'v2')).toBe(false);
    expect(await store.dismiss('l2', 'v1', 'v2', 'Wording only.')).toBe(false);
    expect(relinkRequirementLink).not.toHaveBeenCalled();
    expect(dismissRequirementLink).not.toHaveBeenCalled();
  });

  it('does not require a review for a link refusal other than 412', async () => {
    const { store } = await mount();
    createRequirementLink.mockRejectedValueOnce(failure('conflict'));
    await store.link({ manualTestCaseId: 'case-1' }, 'v2');
    expect(store.linkFailure()?.kind).toBe('conflict');
    expect(store.reviewRequired()).toBe(false);
  });

  it('does not reload the head on a link 412 while the draft has unsaved edits', async () => {
    editor.dirty.set(true);
    const { store } = await mount();
    createRequirementLink.mockRejectedValueOnce(failure('precondition_failed'));
    expect(await store.link({ manualTestCaseId: 'case-1' }, 'v1')).toBe(false);
    expect(editor.head.reload).not.toHaveBeenCalled();
    expect(store.linkFailure()?.kind).toBe('precondition_failed');
  });
});
