import { TestBed } from '@angular/core/testing';
import type {
  ChecklistItemDto,
  GenerationAcceptedRef,
  GenerationDetailDto,
  GenerationOutputRef,
  ManualCaseDetailDto,
} from '@evidgate/sdk';

import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { GenerationReviewStore } from './generation-review.store';

function apiFailure(overrides: Partial<ApiError> = {}): ApiRequestError {
  return new ApiRequestError({
    kind: 'unavailable',
    status: 503,
    code: 'unavailable',
    message: 'failed',
    requestId: 'r1',
    retryable: true,
    details: [],
    retryAfterSeconds: null,
    ...overrides,
  });
}

function outputRef(
  entityKind: GenerationOutputRef['entity_kind'],
  entityId: string,
  versionNo: number,
): GenerationOutputRef {
  return {
    entity_kind: entityKind,
    entity_id: entityId,
    version_id: `v-${entityId}`,
    version_no: versionNo,
    state: 'draft',
    priority_flagged: false,
  };
}

/** An accept publishes the draft, so the answered version is past the draft's. */
function published(
  entityKind: GenerationOutputRef['entity_kind'],
  entityId: string,
  versionNo: number,
): GenerationAcceptedRef {
  return {
    entity_kind: entityKind,
    entity_id: entityId,
    version_id: `v${versionNo}-${entityId}`,
    version_no: versionNo,
  };
}

function detailWith(
  refs: GenerationOutputRef[],
  accepted: GenerationAcceptedRef[] = [],
): GenerationDetailDto {
  return {
    generation_id: 'g1',
    version: 3,
    action: 'checklist',
    state: 'succeeded',
    outcome_code: 'ok',
    progress: { stage: 'validate', eta_class: null },
    cache_hit: false,
    cost_micro: 10,
    created_at: '2026-12-23T00:00:00Z',
    started_at: '2026-12-23T00:00:01Z',
    finished_at: '2026-12-23T00:00:02Z',
    ai_run_id: null,
    ai_settings_ref: {},
    role_profile_ref: {},
    prompt_version: 'p1',
    output_schema_version: '1',
    model: 'm1',
    model_tier: 'small',
    input_hash: 'h1',
    output_refs: refs,
    accepted_refs: accepted,
  };
}

function checklistItem(id: string, version: number): ChecklistItemDto {
  return {
    item_id: id,
    node_id: 'node-1',
    title: `Title ${id}`,
    description: null,
    priority: 'high',
    state: 'draft',
    source: 'ai',
    position: 1,
    version,
  };
}

function manualCase(id: string, version: number): ManualCaseDetailDto {
  return {
    case_id: id,
    code: `CASE-${id}`,
    checklist_item_id: 'c1',
    node_id: 'node-1',
    title: `Case ${id}`,
    description: null,
    precondition: null,
    steps: [],
    priority: 'medium',
    state: 'draft',
    version,
    created_at: '2026-12-23T00:00:00Z',
    updated_at: '2026-12-23T00:00:00Z',
  };
}

describe('GenerationReviewStore', () => {
  const listChecklistItems = vi.fn<AuthoringGenerationDataService['listChecklistItems']>();
  const readManualCase = vi.fn<AuthoringGenerationDataService['readManualCase']>();
  const read = vi.fn<AuthoringGenerationDataService['read']>();
  const accept = vi.fn<AuthoringGenerationDataService['accept']>();
  let store: InstanceType<typeof GenerationReviewStore>;

  beforeEach(() => {
    vi.resetAllMocks();
    listChecklistItems.mockResolvedValue({ items: [], complete: true });
    TestBed.configureTestingModule({
      providers: [
        GenerationReviewStore,
        {
          provide: AuthoringGenerationDataService,
          useValue: { listChecklistItems, readManualCase, read, accept },
        },
      ],
    });
    store = TestBed.inject(GenerationReviewStore);
    store.configure({ canWrite: true, narrow: false });
  });
  afterEach(() => TestBed.resetTestingModule());

  async function settle(): Promise<void> {
    await vi.waitFor(() => expect(store.loading()).toBe(false));
  }

  it('marks drafts ready, read-failed or version-moved and accepts exactly the chosen ready drafts', async () => {
    const refs = [
      outputRef('checklist_item', 'c1', 2),
      outputRef('manual_test_case', 'm1', 1),
      outputRef('checklist_item', 'c2', 1),
      outputRef('manual_test_case', 'm2', 1),
    ];
    listChecklistItems.mockResolvedValue({
      items: [checklistItem('c1', 2), checklistItem('c2', 3)],
      complete: true,
    });
    readManualCase.mockImplementation((_project, id) =>
      id === 'm1'
        ? Promise.resolve(manualCase('m1', 1))
        : Promise.reject(apiFailure({ kind: 'unavailable', status: 503 })),
    );
    accept.mockResolvedValue({
      accepted: [published('checklist_item', 'c1', 3)],
      changed: true,
    });
    store.setRun('project-1', 'g1', detailWith(refs), '"7"');
    await settle();
    const byKey = new Map(store.drafts().map((draft) => [draft.key, draft]));
    expect(byKey.get('checklist_item:c1')?.readiness).toBe('ready');
    expect(byKey.get('manual_test_case:m1')?.readiness).toBe('ready');
    expect(byKey.get('checklist_item:c2')?.readiness).toBe('version_moved');
    expect(byKey.get('manual_test_case:m2')?.readiness).toBe('read_failed');

    store.toggle('checklist_item:c1');
    store.toggle('manual_test_case:m1');
    store.toggle('checklist_item:c2');
    expect(store.selectedKeys()).toEqual(['checklist_item:c1', 'manual_test_case:m1']);

    const accepted = await store.accept();
    expect(accepted).toHaveLength(1);
    const call = accept.mock.calls[0];
    expect(call?.[0]).toBe('project-1');
    expect(call?.[1]).toBe('g1');
    expect(call?.[2]).toEqual({
      refs: [
        { entity_kind: 'checklist_item', entity_id: 'c1', version_no: 2 },
        { entity_kind: 'manual_test_case', entity_id: 'm1', version_no: 1 },
      ],
    });
    expect(call?.[3]).toBe('"7"');
    expect(call?.[4]).toMatch(/^[0-9a-f-]{36}$/);
    expect(store.partial()).toBe(true);
    expect(store.accepted()).toHaveLength(1);
    expect(store.selectedKeys()).toEqual(['manual_test_case:m1']);
    expect(store.drafts().find((d) => d.key === 'checklist_item:c1')?.readiness).toBe('accepted');
  });

  it('keeps the content of accepted drafts so they can still be named', async () => {
    listChecklistItems.mockImplementation((_project, options) =>
      Promise.resolve({
        items:
          options.state === 'active'
            ? [{ ...checklistItem('c1', 3), state: 'active' as const, description: 'kept text' }]
            : [],
        complete: true,
      }),
    );
    readManualCase.mockResolvedValue({
      ...manualCase('m1', 3),
      state: 'approved',
      precondition: 'signed in',
      steps: [{ no: 1, action: 'open', expected: 'shown' }],
    });
    const accepted: GenerationAcceptedRef[] = [
      published('checklist_item', 'c1', 3),
      published('manual_test_case', 'm1', 3),
    ];
    store.setRun(
      'p1',
      'g1',
      detailWith(
        [outputRef('checklist_item', 'c1', 2), outputRef('manual_test_case', 'm1', 2)],
        accepted,
      ),
      '"3"',
    );

    await vi.waitFor(() => expect(store.loading()).toBe(false));

    expect(store.drafts()).toMatchObject([
      { readiness: 'accepted', title: 'Title c1', description: 'kept text' },
      {
        readiness: 'accepted',
        code: 'CASE-m1',
        precondition: 'signed in',
        steps: [{ no: 1, action: 'open', expected: 'shown' }],
      },
    ]);
  });

  it('forgets the previous run on reset so its drafts cannot be shown or accepted', async () => {
    listChecklistItems.mockResolvedValue({ items: [checklistItem('c1', 2)], complete: true });
    store.setRun('project-1', 'g1', detailWith([outputRef('checklist_item', 'c1', 2)]), '"7"');
    await settle();
    store.toggle('checklist_item:c1');

    store.reset();

    expect(store.drafts()).toEqual([]);
    expect(store.acceptRefs()).toEqual([]);
    expect(store.canAccept()).toBe(false);
    expect(store.canWrite()).toBe(true);
  });

  it('accepts nothing on 412, keeps the selection and reloads with the fresh ETag', async () => {
    const refs = [outputRef('checklist_item', 'c1', 2)];
    listChecklistItems.mockResolvedValue({ items: [checklistItem('c1', 2)], complete: true });
    store.setRun('project-1', 'g1', detailWith(refs), '"7"');
    await settle();
    store.toggle('checklist_item:c1');
    accept.mockRejectedValueOnce(
      apiFailure({
        kind: 'precondition_failed',
        status: 412,
        code: 'precondition_failed',
        retryable: false,
      }),
    );
    expect(await store.accept()).toBeNull();
    expect(store.conflict()).toBe(true);
    expect(store.stale()).toBe(true);
    expect(store.accepted()).toBeNull();
    expect(store.selectedKeys()).toEqual(['checklist_item:c1']);
    expect(store.canAccept()).toBe(false);

    read.mockResolvedValue({
      detail: detailWith(refs),
      etag: '"8"',
      retryAfterSeconds: null,
    });
    accept.mockResolvedValue({
      accepted: [published('checklist_item', 'c1', 3)],
      changed: true,
    });
    await store.reload();
    expect(store.conflict()).toBe(false);
    expect(store.stale()).toBe(false);
    expect(store.etag()).toBe('"8"');
    expect(store.selectedKeys()).toEqual(['checklist_item:c1']);
    expect(store.canAccept()).toBe(true);
    await store.accept();
    expect(accept.mock.calls[1]?.[3]).toBe('"8"');
  });

  it('requires authoring:write to accept and leaves the drafts readable', async () => {
    listChecklistItems.mockResolvedValue({ items: [checklistItem('c1', 2)], complete: true });
    store.setRun('project-1', 'g1', detailWith([outputRef('checklist_item', 'c1', 2)]), '"7"');
    await settle();
    store.toggle('checklist_item:c1');
    store.configure({ canWrite: false });
    expect(store.blocking()?.kind).toBe('missing_write_permission');
    expect(store.canAccept()).toBe(false);
    expect(await store.accept()).toBeNull();
    expect(accept).not.toHaveBeenCalled();
    expect(store.drafts()[0]?.readiness).toBe('ready');
  });

  it('reuses the intent key after a lost accept answer', async () => {
    listChecklistItems.mockResolvedValue({ items: [checklistItem('c1', 2)], complete: true });
    store.setRun('project-1', 'g1', detailWith([outputRef('checklist_item', 'c1', 2)]), '"7"');
    await settle();
    store.toggle('checklist_item:c1');
    accept.mockRejectedValueOnce(
      apiFailure({ kind: 'timeout', status: 0, code: 'timeout', retryable: true }),
    );
    expect(await store.accept()).toBeNull();
    expect(store.selectedKeys()).toEqual(['checklist_item:c1']);
    expect(store.canAccept()).toBe(true);
    const firstKey = accept.mock.calls[0]?.[4];
    accept.mockResolvedValue({
      accepted: [published('checklist_item', 'c1', 3)],
      changed: true,
    });
    await store.accept();
    expect(accept.mock.calls[1]?.[4]).toBe(firstKey);
  });

  it('blocks the drafts after a definitive accept refusal until an edit or reload', async () => {
    listChecklistItems.mockResolvedValue({ items: [checklistItem('c1', 2)], complete: true });
    store.setRun('project-1', 'g1', detailWith([outputRef('checklist_item', 'c1', 2)]), '"7"');
    await settle();
    store.toggle('checklist_item:c1');
    accept.mockRejectedValueOnce(
      apiFailure({
        kind: 'validation',
        status: 422,
        code: 'request_invalid',
        retryable: false,
        details: [{ path: '/refs/0', reason: 'checklist_item_retired' }],
      }),
    );
    expect(await store.accept()).toBeNull();
    expect(store.blocking()?.kind).toBe('item_retired');
    expect(store.selectedKeys()).toEqual(['checklist_item:c1']);
    expect(store.canAccept()).toBe(false);
    store.clearSelection();
    store.toggle('checklist_item:c1');
    expect(store.blocking()).toBeNull();
    expect(store.canAccept()).toBe(true);
  });

  async function openOneItem(): Promise<void> {
    listChecklistItems.mockResolvedValue({ items: [checklistItem('c1', 2)], complete: true });
    store.setRun('project-1', 'g1', detailWith([outputRef('checklist_item', 'c1', 2)]), '"7"');
    await settle();
    store.toggle('checklist_item:c1');
  }

  it('reads a published draft as accepted and titled after accept and after the refresh', async () => {
    const refs = [outputRef('checklist_item', 'c1', 1), outputRef('manual_test_case', 'm1', 1)];
    const accepted = [published('checklist_item', 'c1', 2), published('manual_test_case', 'm1', 2)];
    let publishedYet = false;
    listChecklistItems.mockImplementation((_project, options) =>
      Promise.resolve({
        items:
          (options.state === 'active') === publishedYet
            ? [checklistItem('c1', publishedYet ? 2 : 1)]
            : [],
        complete: true,
      }),
    );
    readManualCase.mockImplementation(() =>
      Promise.resolve(
        publishedYet ? { ...manualCase('m1', 2), state: 'approved' } : manualCase('m1', 1),
      ),
    );
    accept.mockResolvedValue({ accepted, changed: true });
    store.setRun('p1', 'g1', detailWith(refs), '"1"');
    await settle();
    store.selectAllReady();
    const done = [
      { readiness: 'accepted', title: 'Title c1' },
      { readiness: 'accepted', title: 'Case m1' },
    ];

    await store.accept();
    expect(store.drafts()).toMatchObject(done);
    expect(store.selectedKeys()).toEqual([]);

    publishedYet = true;
    store.setRun('p1', 'g1', detailWith(refs, accepted), '"2"');
    await settle();
    expect(store.drafts()).toMatchObject(done);
  });

  it.each([
    ['a reload', () => store.reload()],
    [
      'a newer run detail',
      async () => {
        store.setRun('project-1', 'g1', detailWith([outputRef('checklist_item', 'c1', 2)]), '"8"');
        await settle();
      },
    ],
  ])('unlocks the review when %s aborts a pending accept', async (_what, replace) => {
    await openOneItem();
    accept.mockImplementation(
      (_project, _run, _body, _etag, _key, signal) =>
        new Promise((_resolve, reject) => {
          signal?.addEventListener('abort', () => reject(new DOMException('', 'AbortError')));
        }),
    );
    read.mockResolvedValue({
      detail: detailWith([outputRef('checklist_item', 'c1', 2)]),
      etag: '"8"',
      retryAfterSeconds: null,
    });
    const pending = store.accept();
    expect(store.accepting()).toBe(true);

    await replace();

    await expect(pending).resolves.toBeNull();
    expect(store.accepting()).toBe(false);
    expect(store.canAccept()).toBe(true);
  });

  it('sends no second accept until the Retry-After wait is over', async () => {
    await openOneItem();
    vi.useFakeTimers();
    try {
      accept.mockRejectedValue(
        apiFailure({
          kind: 'rate_limited',
          status: 429,
          code: 'rate_limited',
          retryAfterSeconds: 30,
        }),
      );
      await store.accept();
      expect(store.canAccept()).toBe(false);
      await store.accept();
      expect(accept).toHaveBeenCalledTimes(1);

      await vi.advanceTimersByTimeAsync(30_000);
      expect(store.canAccept()).toBe(true);
    } finally {
      vi.useRealTimers();
    }
  });

  it('reads at most five cases at once and still reads every one', async () => {
    const ids = Array.from({ length: 12 }, (_, index) => `m${index}`);
    const answers: (() => void)[] = [];
    readManualCase.mockImplementation(
      (_project, id) =>
        new Promise((resolve) => {
          answers.push(() => resolve(manualCase(id, 1)));
        }),
    );
    store.setRun(
      'p1',
      'g1',
      detailWith(ids.map((id) => outputRef('manual_test_case', id, 1))),
      '"1"',
    );
    await vi.waitFor(() => expect(answers).toHaveLength(5));
    expect(readManualCase).toHaveBeenCalledTimes(5);

    for (let next = 0; next < ids.length; next += 1) {
      await vi.waitFor(() => expect(answers.length).toBeGreaterThan(next));
      expect(answers.length - next).toBeLessThanOrEqual(5);
      answers[next]?.();
    }
    await settle();
    expect(store.readyDrafts()).toHaveLength(12);
  });

  it('marks a failed checklist read and a missing case as unaccepting states', async () => {
    const refs = [outputRef('checklist_item', 'c1', 2), outputRef('manual_test_case', 'm1', 1)];
    listChecklistItems.mockRejectedValue(apiFailure({ kind: 'unavailable', status: 503 }));
    readManualCase.mockRejectedValue(
      apiFailure({ kind: 'not_found', status: 404, code: 'not_found', retryable: false }),
    );
    store.setRun('project-1', 'g1', detailWith(refs), '"7"');
    await settle();
    const byKey = new Map(store.drafts().map((draft) => [draft.key, draft]));
    expect(byKey.get('checklist_item:c1')?.readiness).toBe('read_failed');
    expect(byKey.get('manual_test_case:m1')?.readiness).toBe('version_moved');
    store.toggle('checklist_item:c1');
    store.toggle('manual_test_case:m1');
    expect(store.selectedKeys()).toEqual([]);
    expect(store.canAccept()).toBe(false);
  });
});
