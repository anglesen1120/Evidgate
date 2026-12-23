import { TestBed } from '@angular/core/testing';
import type {
  CreateGenerationRequest,
  GenerationCreateResponse,
  GenerationEstimateResponse,
  GenerationRoleProfileRef,
  IntakeStatusResponse,
} from '@evidgate/sdk';

import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { GenerationFlowStore } from './generation-flow.store';
import { deferred } from './generation.testing';

const PROFILE: GenerationRoleProfileRef = { profile_id: 'tpl-1', version_no: 3, source: 'seed' };
const REQUEST: CreateGenerationRequest = {
  action: 'checklist',
  intake_id: 'i1',
  feature_node_id: 'node-1',
  role_profile_ref: PROFILE,
};

function refusal(overrides: Partial<ApiError> = {}): ApiRequestError {
  return new ApiRequestError({
    kind: 'validation',
    status: 422,
    code: 'request_invalid',
    message: 'refused',
    requestId: 'r1',
    retryable: false,
    details: [],
    retryAfterSeconds: null,
    ...overrides,
  });
}

function estimate(overrides: Partial<GenerationEstimateResponse> = {}): GenerationEstimateResponse {
  return {
    model_tier: 'small',
    cache_hit: false,
    credit_cost_micro: 500,
    credits_available_micro: 2_000,
    cap_blocked: false,
    opt_in: 'on',
    output_kind: 'checklist',
    output_schema_version: '1',
    ...overrides,
  };
}

const receipt: GenerationCreateResponse = {
  generation_id: 'g1',
  state: 'queued',
  model_tier: 'small',
  cache_hit: false,
  credit_cost_micro: 500,
};

const readyIntake = {
  intake_id: 'i1',
  state: 'ready' as const,
  caps: {} as never,
  version: 1,
};

describe('GenerationFlowStore', () => {
  const createIntake = vi.fn<AuthoringGenerationDataService['createIntake']>();
  const getIntake = vi.fn<AuthoringGenerationDataService['getIntake']>();
  const seedRoleProfile = vi.fn<AuthoringGenerationDataService['seedRoleProfile']>();
  const estimateCall = vi.fn<AuthoringGenerationDataService['estimate']>();
  const create = vi.fn<AuthoringGenerationDataService['create']>();
  let store: InstanceType<typeof GenerationFlowStore>;

  beforeEach(() => {
    vi.resetAllMocks();
    createIntake.mockResolvedValue(readyIntake);
    seedRoleProfile.mockResolvedValue({ ref: PROFILE, name: 'QA', code: 'qa', version: 3 });
    estimateCall.mockResolvedValue(estimate());
    create.mockResolvedValue(receipt);
    TestBed.configureTestingModule({
      providers: [
        GenerationFlowStore,
        {
          provide: AuthoringGenerationDataService,
          useValue: { createIntake, getIntake, seedRoleProfile, estimate: estimateCall, create },
        },
      ],
    });
    store = TestBed.inject(GenerationFlowStore);
    store.configure({ projectId: 'project-1', locale: 'en', canGenerate: true, narrow: false });
  });
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.useRealTimers();
  });

  async function checklistReady(): Promise<void> {
    store.setRequirement('Synthetic requirement');
    store.setFeatureNode('node-1');
    await store.prepare();
  }

  it('walks checklist intake -> estimate -> confirm -> create and sends the request body', async () => {
    create.mockResolvedValue({ ...receipt, credit_cost_micro: 120 });
    await checklistReady();
    expect(createIntake.mock.calls[0]?.slice(0, 2)).toEqual([
      'project-1',
      { kind: 'text', feature_node_id: 'node-1', text: 'Synthetic requirement' },
    ]);
    expect(estimateCall.mock.calls[0]?.slice(0, 2)).toEqual(['project-1', REQUEST]);
    expect(store.canConfirm()).toBe(true);
    expect(store.canCreate()).toBe(false);
    expect(await store.submit()).toBeNull();
    expect(create).not.toHaveBeenCalled();

    expect(store.confirm()).toBe(true);
    expect(store.canCreate()).toBe(true);
    const answer = await store.submit();
    expect(answer?.generation_id).toBe('g1');
    expect(store.generationId()).toBe('g1');
    expect(create.mock.calls[0]?.[2]).toMatch(/^[0-9a-f-]{36}$/);
    expect(store.canCreate()).toBe(false);
    expect(await store.submit()).toBeNull();
    expect(create).toHaveBeenCalledTimes(1);
  });

  it('keeps what the attachment settles to while a test-case create is running', async () => {
    store.setOutputKind('test_case');
    store.toggleItem('item-1');
    estimateCall.mockResolvedValue(estimate({ output_kind: 'test_case' }));
    store.setAttachment(true, null);
    await store.prepare();
    store.confirm();
    const answer = deferred<typeof receipt>();
    create.mockReturnValue(answer.promise);
    const submitted = store.submit();
    // The scan finishes while the create is on the wire; the attachment says so only once.
    store.setAttachment(false, null);
    answer.resolve(receipt);
    expect((await submitted)?.generation_id).toBe('g1');
    expect(store.attachmentPending()).toBe(false);
  });

  it('creates test cases from 1-10 selected active items without an intake', async () => {
    store.setOutputKind('test_case');
    store.toggleItem('item-1');
    store.toggleItem('item-2');
    estimateCall.mockResolvedValue(estimate({ output_kind: 'test_case' }));
    await store.prepare();
    expect(createIntake).not.toHaveBeenCalled();
    const body = estimateCall.mock.calls[0]?.[1];
    expect(body?.action).toBe('test_case');
    expect(body?.checklist_item_ids).toEqual(['item-1', 'item-2']);
    expect(body?.intake_id).toBeUndefined();
  });

  it('bounds the selection at 10 items and drops the estimate on any input edit', async () => {
    store.setOutputKind('test_case');
    for (let i = 0; i < 12; i += 1) store.toggleItem(`item-${i}`);
    expect(store.selectedItemIds()).toHaveLength(10);
    await store.prepare();
    expect(store.confirm()).toBe(true);
    store.toggleItem('item-0');
    expect(store.selectedItemIds()).toHaveLength(9);
    expect(store.estimateForInput()).toBeNull();
    expect(store.confirmedSignature()).toBeNull();
    expect(store.canConfirm()).toBe(false);
    expect(await store.submit()).toBeNull();
    expect(create).not.toHaveBeenCalled();
  });

  it('drops the estimate and confirmation when requirement text or node changes', async () => {
    await checklistReady();
    expect(store.canConfirm()).toBe(true);
    store.setRequirement('Changed requirement');
    expect(store.estimate()).toBeNull();
    expect(store.canConfirm()).toBe(false);
    await checklistReady();
    store.confirm();
    store.setFeatureNode('node-2');
    expect(store.confirmedSignature()).toBeNull();
    expect(store.estimateForInput()).toBeNull();
  });

  it('blocks each estimate condition with its own typed state', async () => {
    await checklistReady();
    estimateCall.mockResolvedValueOnce(estimate({ opt_in: 'off' }));
    store.setRequirement('Retry');
    await store.prepare();
    expect(store.blocking()?.kind).toBe('opt_in_off');
    expect(store.canConfirm()).toBe(false);

    const cases: [Partial<GenerationEstimateResponse>, string][] = [
      [{ opt_in: 'pending' }, 'opt_in_pending'],
      [{ opt_in: 'unavailable' }, 'opt_in_unavailable'],
      [{ credit_cost_micro: Number.NaN }, 'cost_unavailable'],
      [{ credits_available_micro: 0, cap_blocked: true }, 'credits_exhausted'],
      [{ credits_available_micro: null, cap_blocked: true }, 'balance_unavailable'],
    ];
    for (const [overrides, kind] of cases) {
      estimateCall.mockResolvedValueOnce(estimate(overrides));
      await store.prepare();
      expect(store.blocking()?.kind, kind).toBe(kind);
      expect(store.canConfirm()).toBe(false);
    }
  });

  it('shows cache_hit at cost 0 and lets it confirm with no displayed balance', async () => {
    estimateCall.mockResolvedValue(
      estimate({ cache_hit: true, credit_cost_micro: 900, credits_available_micro: null }),
    );
    await checklistReady();
    expect(store.cacheHit()).toBe(true);
    expect(store.costMicro()).toBe(0);
    expect(store.blocking()).toBeNull();
    expect(store.canConfirm()).toBe(true);
  });

  it('maps every pre-request blocking reason distinctly and sends nothing', async () => {
    expect(store.blocking()?.kind).toBe('empty_requirement');
    store.setRequirement('Requirements');
    expect(store.blocking()?.kind).toBe('missing_feature_node');
    store.setFeatureNode('node-1');
    store.configure({ canGenerate: false });
    expect(store.blocking()?.kind).toBe('missing_generate_permission');
    store.configure({ canGenerate: true, narrow: true });
    expect(store.blocking()?.kind).toBe('narrow_read_only');
    await store.prepare();
    expect(createIntake).not.toHaveBeenCalled();
    store.configure({ narrow: false });
    store.setOutputKind('test_case');
    expect(store.blocking()?.kind).toBe('items_required');
  });

  it('classifies an estimate refusal and a missing seed profile as distinct blocking states', async () => {
    const cases: [ApiRequestError, string][] = [
      [
        refusal({ kind: 'forbidden', status: 403, code: 'forbidden' }),
        'missing_generate_permission',
      ],
      [
        refusal({ details: [{ path: '/role_profile_ref', reason: 'profile_retired' }] }),
        'profile_retired',
      ],
      [
        refusal({
          kind: 'unavailable',
          status: 503,
          code: 'unavailable',
          details: [{ path: '/routing', reason: 'routing_unconfigured' }],
        }),
        'routing_unconfigured',
      ],
      [refusal({ kind: 'unavailable', status: 503, code: 'unavailable' }), 'gateway_unavailable'],
      [
        refusal({ kind: 'unexpected', status: 500, code: 'unexpected_status' }),
        'estimate_unreadable',
      ],
    ];
    for (const [error, kind] of cases) {
      estimateCall.mockRejectedValueOnce(error);
      store.setRequirement(`Case ${kind}`);
      store.setFeatureNode('node-1');
      await store.prepare();
      expect(store.blocking()?.kind, kind).toBe(kind);
      expect(store.canConfirm()).toBe(false);
    }
    seedRoleProfile.mockResolvedValueOnce(null);
    await checklistReady();
    expect(store.blocking()?.kind).toBe('no_seed_profile');
    expect(estimateCall).toHaveBeenCalledTimes(cases.length);
  });

  it('reuses one Idempotency-Key for a confirmed intent whose answer was lost', async () => {
    await checklistReady();
    store.confirm();
    create.mockRejectedValueOnce(
      refusal({ kind: 'timeout', status: 0, code: 'timeout', retryable: true }),
    );
    expect(await store.submit()).toBeNull();
    expect(store.lastError()?.kind).toBe('timeout');
    expect(store.confirmedSignature()).toBe(store.signature());
    const key = create.mock.calls[0]?.[2];
    await store.submit();
    expect(create).toHaveBeenCalledTimes(2);
    expect(create.mock.calls[1]?.[2]).toBe(key);
  });

  it('holds a retryable create until the server wait ends, even through a new estimate', async () => {
    vi.useFakeTimers();
    await checklistReady();
    store.confirm();
    create.mockRejectedValueOnce(
      refusal({ kind: 'unavailable', status: 503, retryable: true, retryAfterSeconds: 30 }),
    );
    expect(await store.submit()).toBeNull();
    expect(store.canCreate()).toBe(false);
    await store.prepare();
    expect(estimateCall).toHaveBeenCalledTimes(1);
    expect(store.lastError()?.retryAfterSeconds).toBe(30);
    expect(await store.submit()).toBeNull();
    await vi.advanceTimersByTimeAsync(29_999);
    expect(store.canCreate()).toBe(false);
    expect(create).toHaveBeenCalledTimes(1);
    await vi.advanceTimersByTimeAsync(1);
    expect(store.canCreate()).toBe(true);
    expect(await store.submit()).toEqual(receipt);
  });

  it('drops the create wait when the input changes', async () => {
    await checklistReady();
    store.confirm();
    create.mockRejectedValueOnce(
      refusal({ kind: 'unavailable', status: 503, retryable: true, retryAfterSeconds: 30 }),
    );
    await store.submit();
    store.setRequirement('Another requirement');
    await store.prepare();
    expect(store.confirm()).toBe(true);
    expect(store.canCreate()).toBe(true);
  });

  it('ends the intent on a definitive refusal and requires a new confirmation', async () => {
    await checklistReady();
    store.confirm();
    create.mockRejectedValueOnce(
      refusal({
        kind: 'rate_limited',
        status: 429,
        code: 'quota_exceeded',
        details: [{ path: 'healing', reason: 'ai_credit_exhausted' }],
      }),
    );
    expect(await store.submit()).toBeNull();
    const firstKey = create.mock.calls[0]?.[2];
    expect(store.blocking()?.kind).toBe('credits_exhausted');
    expect(store.confirmedSignature()).toBeNull();
    expect(store.canCreate()).toBe(false);
    await checklistReady();
    store.confirm();
    await store.submit();
    expect(create.mock.calls.at(-1)?.[2]).not.toBe(firstKey);
  });

  it('turns the same submit pressed twice into one request', async () => {
    await checklistReady();
    store.confirm();
    const pending = deferred<GenerationCreateResponse>();
    create.mockReturnValueOnce(pending.promise);
    const first = store.submit();
    const second = store.submit();
    expect(await second).toBeNull();
    expect(create).toHaveBeenCalledTimes(1);
    pending.resolve(receipt);
    expect(await first).toEqual(receipt);
  });

  it('polls a received intake until ready and blocks a rejected one with its failure code', async () => {
    vi.useFakeTimers();
    createIntake.mockResolvedValue({ ...readyIntake, state: 'received' });
    getIntake
      .mockResolvedValueOnce({
        ...readyIntake,
        kind: 'text',
        state: 'received',
      })
      .mockResolvedValueOnce({ ...readyIntake, kind: 'text', state: 'ready' });
    store.setRequirement('Slow intake');
    store.setFeatureNode('node-1');
    const pending = store.prepare();
    await vi.advanceTimersByTimeAsync(2_000);
    await vi.advanceTimersByTimeAsync(2_000);
    await pending;
    expect(getIntake).toHaveBeenCalledTimes(2);
    expect(store.estimateForInput()).not.toBeNull();

    const rejected: IntakeStatusResponse = {
      ...readyIntake,
      kind: 'text',
      state: 'rejected',
      failure_code: 'extraction_failed',
    };
    createIntake.mockResolvedValue({ ...readyIntake, state: 'received' });
    getIntake.mockResolvedValue(rejected);
    store.setRequirement('Rejected intake');
    const failed = store.prepare();
    await vi.advanceTimersByTimeAsync(2_000);
    await failed;
    expect(store.blocking()).toMatchObject({ kind: 'intake_rejected', code: 'extraction_failed' });
  });

  it('drops a stale estimate and in-flight create after the project changes', async () => {
    store.setRequirement('Requirement');
    store.setFeatureNode('node-1');
    const slowEstimate = deferred<GenerationEstimateResponse>();
    estimateCall.mockReturnValueOnce(slowEstimate.promise);
    const preparing = store.prepare();
    await vi.waitFor(() => expect(estimateCall).toHaveBeenCalled());
    store.configure({ projectId: 'project-2' });
    expect(store.requirement()).toBe('');
    expect(store.projectId()).toBe('project-2');
    slowEstimate.resolve(estimate());
    await preparing;
    expect(store.estimate()).toBeNull();
    expect(store.preparing()).toBe(false);

    store.setRequirement('Requirement on two');
    store.setFeatureNode('node-1');
    estimateCall.mockResolvedValue(estimate());
    await store.prepare();
    store.confirm();
    const slowCreate = deferred<GenerationCreateResponse>();
    create.mockReturnValueOnce(slowCreate.promise);
    const submitting = store.submit();
    await vi.waitFor(() => expect(create).toHaveBeenCalled());
    store.configure({ projectId: 'project-3' });
    slowCreate.resolve(receipt);
    expect(await submitting).toBeNull();
    expect(store.generationId()).toBeNull();
  });
});
