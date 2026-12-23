import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { GenerationEstimateResponse, NodeDto } from '@evidgate/sdk';

import { AiSettingsDataService } from '../../../core/data/ai-settings-data.service';
import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import type { ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { AuthoringDataService } from '../authoring-data.service';
import {
  apiFailure,
  checklistItem,
  detailWith,
  narrowStub,
  outputRef,
  PROJECT,
  RUN,
} from './generation-stages.testing';
import { BLOCKING_TEXT } from './generation-messages';
import type { BlockingKind } from './generation-models';
import { GenerationPage } from './generation.page';

const BASE = `/orgs/org-1/projects/${PROJECT}/generation`;

interface RefusalCase {
  readonly name: string;
  readonly failure: Partial<ApiError>;
  readonly kind: BlockingKind;
}

const REASON_REFUSALS: readonly (readonly [string, BlockingKind, string])[] = [
  ['input_not_found', 'input_not_found', '/intake_id'],
  ['image_input_not_supported', 'image_input_not_supported', '/input'],
  ['input_state_invalid', 'input_state_invalid', '/intake_id'],
  ['feature_node_mismatch', 'feature_node_mismatch', '/feature_node_id'],
  ['feature_node_not_found', 'feature_node_not_found', '/feature_node_id'],
  ['parent_kind_invalid', 'parent_kind_invalid', '/parent_id'],
  ['required', 'items_required', '/checklist_item_ids'],
  ['too_many_items', 'items_too_many', '/checklist_item_ids'],
  ['duplicate', 'items_duplicate', '/checklist_item_ids'],
  ['checklist_item_not_found', 'item_not_found', '/checklist_item_ids/0'],
  ['checklist_item_retired', 'item_retired', '/checklist_item_ids/0'],
  ['profile_not_found', 'profile_not_found', '/role_profile_ref'],
  ['profile_retired', 'profile_retired', '/role_profile_ref'],
  ['output_kind_not_allowed', 'output_kind_not_allowed', '/role_profile_ref'],
  ['input_too_large', 'input_too_large', '/requirement'],
  ['action_not_available', 'action_not_available', '/action'],
  ['not_supported', 'not_supported', '/extra'],
];

const REFUSAL_CASES: readonly RefusalCase[] = [
  {
    name: 'ai_credit_exhausted',
    kind: 'credits_exhausted',
    failure: {
      status: 429,
      kind: 'rate_limited',
      code: 'quota_exceeded',
      retryable: false,
      details: [{ path: 'healing', reason: 'ai_credit_exhausted' }],
    },
  },
  {
    name: 'healing_provider_not_approved',
    kind: 'healing_provider_not_approved',
    failure: {
      status: 403,
      kind: 'forbidden',
      code: 'healing_provider_not_approved',
      retryable: false,
    },
  },
  {
    name: 'healing_unavailable',
    kind: 'healing_unavailable',
    failure: { status: 503, kind: 'unavailable', code: 'healing_unavailable', retryable: false },
  },
  {
    name: 'routing_unconfigured',
    kind: 'routing_unconfigured',
    failure: {
      status: 503,
      kind: 'unavailable',
      code: 'unavailable',
      retryable: false,
      details: [{ path: '/routing', reason: 'routing_unconfigured' }],
    },
  },
  {
    name: 'idempotency_conflict',
    kind: 'idempotency_conflict',
    failure: { status: 409, kind: 'conflict', code: 'idempotency_conflict', retryable: false },
  },
  ...REASON_REFUSALS.map(([name, kind, path]) => ({
    name,
    kind,
    failure: {
      status: 422,
      kind: 'validation',
      code: 'request_invalid',
      retryable: false,
      details: [{ path, reason: name }],
    } satisfies Partial<ApiError>,
  })),
];
const NODE: NodeDto = {
  node_id: 'node-1',
  parent_id: null,
  kind: 'feature',
  title: 'Checkout',
  position: 1,
  version: 1,
  child_count: 0,
  item_count: 0,
};

function estimate(overrides: Partial<GenerationEstimateResponse> = {}): GenerationEstimateResponse {
  return {
    model_tier: 'small',
    cache_hit: false,
    credit_cost_micro: 500_000,
    credits_available_micro: 2_000_000,
    cap_blocked: false,
    opt_in: 'on',
    output_kind: 'checklist',
    output_schema_version: 'checklist.v1',
    ...overrides,
  };
}

describe('GenerationPage', () => {
  provideLayoutTestStubs();
  const data = {
    createIntake: vi.fn<AuthoringGenerationDataService['createIntake']>(),
    getIntake: vi.fn<AuthoringGenerationDataService['getIntake']>(),
    seedRoleProfile: vi.fn<AuthoringGenerationDataService['seedRoleProfile']>(),
    estimate: vi.fn<AuthoringGenerationDataService['estimate']>(),
    create: vi.fn<AuthoringGenerationDataService['create']>(),
    read: vi.fn<AuthoringGenerationDataService['read']>(),
    cancel: vi.fn<AuthoringGenerationDataService['cancel']>(),
    listChecklistItems: vi.fn<AuthoringGenerationDataService['listChecklistItems']>(),
  };
  let harness: RouterTestingHarness;

  beforeEach(() => {
    vi.resetAllMocks();
    data.createIntake.mockResolvedValue({
      intake_id: 'i1',
      state: 'ready',
      caps: {} as never,
      version: 1,
    });
    data.seedRoleProfile.mockResolvedValue({
      ref: { profile_id: 'tpl-1', version_no: 3, source: 'seed' },
      name: 'QA',
      code: 'qa',
      version: 3,
    });
    data.estimate.mockResolvedValue(estimate());
    data.create.mockResolvedValue({
      generation_id: RUN,
      state: 'queued',
      model_tier: 'small',
      cache_hit: false,
      credit_cost_micro: 500_000,
    });
    data.read.mockResolvedValue({
      detail: detailWith([], {
        state: 'queued',
        outcome_code: null,
        progress: { stage: 'queued', eta_class: 'short' },
      }),
      etag: '"1"',
      retryAfterSeconds: null,
    });
  });

  async function open(
    url: string,
    options: { permissions?: readonly string[]; narrow?: boolean } = {},
  ): Promise<HTMLElement> {
    const permissions = options.permissions ?? ['authoring:read', 'authoring:generate'];
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          {
            path: 'orgs/:orgId/projects/:projectId/generation',
            component: GenerationPage,
          },
        ]),
        { provide: AuthoringGenerationDataService, useValue: data },
        {
          provide: AuthoringDataService,
          useValue: { listTree: () => Promise.resolve({ items: [NODE], next_cursor: null }) },
        },
        {
          provide: AiSettingsDataService,
          useValue: { read: () => Promise.resolve({ view: { version_no: 4 }, etag: '"4"' }) },
        },
        {
          provide: SessionStore,
          useValue: {
            currentProject: signal({ id: PROJECT, name: 'Storefront' }),
            currentOrg: signal({ id: 'org-1' }),
            has: (code: string) => permissions.includes(code),
          },
        },
        { provide: NarrowMutationPolicy, useValue: narrowStub(options.narrow ?? false) },
      ],
    });
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url, GenerationPage);
    await settle();
    return harness.routeNativeElement!;
  }

  async function settle(): Promise<void> {
    for (let n = 0; n < 5; n += 1) {
      await new Promise((resolve) => setTimeout(resolve));
      await harness.fixture.whenStable();
    }
  }

  function find(selector: string): HTMLElement | null {
    return document.querySelector<HTMLElement>(selector);
  }

  async function click(selector: string): Promise<void> {
    const element = find(selector);
    if (element === null) throw new Error(`nothing matches ${selector}`);
    element.click();
    await settle();
  }

  async function type(text: string): Promise<void> {
    const area = find('textarea') as HTMLTextAreaElement;
    area.value = text;
    area.dispatchEvent(new Event('input'));
    await settle();
  }

  async function chooseStage(label: string): Promise<void> {
    await click('#generation-step');
    const option = [...document.querySelectorAll<HTMLElement>('[role="option"]')].find((item) =>
      item.textContent?.includes(label),
    );
    if (option === undefined) throw new Error(`no step option ${label}`);
    option.click();
    await settle();
  }

  async function analyse(): Promise<void> {
    await open(`${BASE}?node=node-1`);
    await type('A shopper can pay with a saved card.');
    await click('[data-generation-analyse]');
  }

  it('asks for an estimate and creates nothing until the dialog is confirmed', async () => {
    await analyse();
    expect(data.estimate).toHaveBeenCalledTimes(1);
    await click('[data-generation-generate]');
    expect(find('[data-preflight-dialog]')).not.toBeNull();
    expect(data.create).not.toHaveBeenCalled();
    await click('[data-preflight-cancel]');
    expect(data.create).not.toHaveBeenCalled();
    expect(TestBed.inject(Router).url).not.toContain('run=');
  });

  it('requests one generation on a double confirm and binds the run to the URL', async () => {
    await analyse();
    await click('[data-generation-generate]');
    const confirm = find('[data-preflight-confirm]')!;
    confirm.click();
    confirm.click();
    await settle();
    expect(data.create).toHaveBeenCalledTimes(1);
    expect(TestBed.inject(Router).url).toContain(`run=${RUN}`);
    expect(find('[data-run-state]')?.textContent?.trim()).toBeTruthy();
  });

  it('discards the estimate when the input is edited', async () => {
    await analyse();
    expect(find('[data-generation-generate]')).not.toBeNull();
    await click('[data-stage-tab="input"]');
    await type('A shopper can pay with a saved card or a new one.');
    await click('[data-stage-tab="estimate"]');
    expect(find('[data-generation-generate]')).toBeNull();
    expect(find('[data-estimate-cost]')).toBeNull();
    expect(data.create).not.toHaveBeenCalled();
  });

  it.each([
    ['opt_in_off', { opt_in: 'off' }],
    ['opt_in_pending', { opt_in: 'pending' }],
    ['opt_in_unavailable', { opt_in: 'unavailable' }],
    ['cap_blocked', { cap_blocked: true }],
    ['cost_unavailable', { credit_cost_micro: null }],
    ['balance_unavailable', { credits_available_micro: null }],
    ['credits_exhausted', { credits_available_micro: 0 }],
  ] as const)('shows the %s sentence with manual authoring and no confirm', async (kind, patch) => {
    data.estimate.mockResolvedValue(estimate(patch as Partial<GenerationEstimateResponse>));
    await analyse();
    const blocked = find('[data-generation-blocked]');
    expect(blocked?.dataset['kind']).toBe(kind);
    expect(blocked?.textContent).toContain(BLOCKING_TEXT[kind].en);
    expect(find('[data-generation-generate]')).toBeNull();
    expect(find('[data-generation-manual]')).not.toBeNull();
  });

  it('shows the refusal sentence and the server code when the estimate is refused', async () => {
    data.estimate.mockRejectedValue(
      apiFailure({ details: [{ path: '/routing', reason: 'routing_unconfigured' }] }),
    );
    await analyse();
    const blocked = find('[data-generation-blocked]');
    expect(blocked?.dataset['kind']).toBe('routing_unconfigured');
    expect(blocked?.textContent).toContain(BLOCKING_TEXT.routing_unconfigured.en);
    expect(find('[data-generation-generate]')).toBeNull();
  });

  it('shows the same run after a reload with the run in the URL', async () => {
    const page = await open(`${BASE}?run=${RUN}`);
    expect(data.read).toHaveBeenCalledWith(PROJECT, RUN, expect.anything());
    expect(page.textContent).toContain(RUN);
    expect(find('[data-step-state="current"]')?.dataset['step']).toBe('queued');
    expect(find('[data-generation-cancel]')).not.toBeNull();
    expect(data.create).not.toHaveBeenCalled();
  });

  it('shows a reader the run with no actions', async () => {
    await open(`${BASE}?run=${RUN}`, { permissions: ['authoring:read'] });
    expect(find('[data-run-state]')).not.toBeNull();
    expect(find('[data-generation-cancel]')).toBeNull();
    await click('[data-stage-tab="input"]');
    expect(find('[data-generation-analyse]')).toBeNull();
    expect((find('textarea') as HTMLTextAreaElement).readOnly).toBe(true);
    expect(find('[data-generation-denied]')).not.toBeNull();
  });

  it('cancels only after the second confirm', async () => {
    data.cancel.mockResolvedValue({ changed: true, state: 'canceled' } as never);
    await open(`${BASE}?run=${RUN}`);
    await click('[data-generation-cancel]');
    expect(data.cancel).not.toHaveBeenCalled();
    await click('[data-cancel-confirm]');
    expect(data.cancel).toHaveBeenCalledTimes(1);
  });

  it('shows a failed run with its code and retries only through a new estimate', async () => {
    data.read.mockResolvedValue({
      detail: detailWith([], {
        state: 'failed',
        outcome_code: 'timeout',
        progress: { stage: 'generate', eta_class: null },
        error: { code: 'llm_timeout', retryable: true, stage: 'generate' },
      }),
      etag: '"2"',
      retryAfterSeconds: null,
    });
    await open(`${BASE}?run=${RUN}`);
    expect(find('[data-outcome-code]')?.textContent?.trim()).toBe('timeout');
    expect(find('[data-outcome-error]')?.textContent?.trim()).toBe('llm_timeout');
    expect(find('[data-outcome-error-sentence]')?.textContent).toContain('did not answer');
    await click('[data-generation-retry]');
    expect(find('textarea')).not.toBeNull();
    expect(data.create).not.toHaveBeenCalled();
  });

  it('offers no mutation on a narrow screen', async () => {
    await open(`${BASE}?run=${RUN}`, { narrow: true });
    expect(find('[data-run-state]')).not.toBeNull();
    expect(find('[data-generation-cancel]')).toBeNull();
    expect(find('[data-stage-tab]')).toBeNull();
    expect(find('app-desktop-required-notice')?.textContent?.trim()).toBeTruthy();
    expect(data.create).not.toHaveBeenCalled();
  });

  it('numbers each step tab once', async () => {
    await open(`${BASE}?node=node-1`);
    expect(find('[data-stage-tab="input"]')?.textContent?.trim()).toBe('1 · Input');
    expect(find('[data-stage-tab="cases"]')?.textContent?.trim()).toBe('5 · Test cases');
  });

  it('gives every create refusal its own sentence', () => {
    const sentences = REFUSAL_CASES.map((refusal) => BLOCKING_TEXT[refusal.kind].en);
    expect(new Set(sentences).size).toBe(sentences.length);
    expect(sentences).not.toContain(BLOCKING_TEXT.unknown_refusal.en);
  });

  it.each(REFUSAL_CASES.map((refusal) => [refusal.name, refusal] as const))(
    'shows the %s create refusal with its sentence, manual authoring and no result',
    async (_name, refusal) => {
      data.create.mockRejectedValue(apiFailure(refusal.failure));
      await analyse();
      await click('[data-generation-generate]');
      await click('[data-preflight-confirm]');
      const blocked = find('[data-generation-blocked]');
      expect(blocked?.dataset['kind']).toBe(refusal.kind);
      expect(blocked?.textContent).toContain(BLOCKING_TEXT[refusal.kind].en);
      const manual = find('[data-generation-manual]');
      expect(manual).not.toBeNull();
      expect(manual?.getAttribute('href')).toBe(`/orgs/org-1/projects/${PROJECT}/authoring`);
      expect(find('[data-generation-outcome]')).toBeNull();
      expect(find('[data-run-state]')).toBeNull();
      expect(find('[data-accepted]')).toBeNull();
      expect(find('[data-accept-bar]')).toBeNull();
      expect(find('[data-step]')).toBeNull();
      expect(TestBed.inject(Router).url).not.toContain('run=');
    },
  );

  it('offers no input edit, estimate or confirm control on a narrow screen', async () => {
    await open(BASE, { narrow: true });
    const area = find('app-generation-input-stage textarea') as HTMLTextAreaElement | null;
    expect(area?.readOnly).toBe(true);
    const nodeTrigger = find('app-generation-input-stage hlm-select button') as HTMLButtonElement;
    expect(nodeTrigger.disabled).toBe(true);
    expect(find('[data-generation-analyse]')).toBeNull();
    expect(find('[data-generation-generate]')).toBeNull();
    await chooseStage('Credit estimate');
    expect(find('[data-generation-blocked]')?.dataset['kind']).toBe('narrow_read_only');
    expect(find('[data-generation-estimate-now]')).toBeNull();
    expect(find('[data-generation-reestimate]')).toBeNull();
    expect(find('[data-generation-generate]')).toBeNull();
    expect(find('[data-preflight-confirm]')).toBeNull();
    expect(find('[data-generation-manual]')).not.toBeNull();
  });

  it('offers no retry or cancel control on a narrow screen', async () => {
    data.read.mockResolvedValue({
      detail: detailWith([], {
        state: 'failed',
        outcome_code: 'timeout',
        progress: { stage: 'generate', eta_class: null },
      }),
      etag: '"2"',
      retryAfterSeconds: null,
    });
    await open(`${BASE}?run=${RUN}`, {
      narrow: true,
      permissions: ['authoring:read', 'authoring:generate'],
    });
    expect(find('app-generation-outcome')).not.toBeNull();
    expect(find('[data-generation-retry]')).toBeNull();
    expect(find('[data-generation-cancel]')).toBeNull();
    expect(find('[data-outcome-code]')?.textContent?.trim()).toBe('timeout');
  });

  it('offers no accept control on a narrow screen for a succeeded run', async () => {
    data.listChecklistItems.mockResolvedValue({ items: [checklistItem('c1')], complete: true });
    data.read.mockResolvedValue({
      detail: detailWith([outputRef('checklist_item', 'c1')], {
        state: 'succeeded',
        outcome_code: 'ok',
        progress: { stage: 'validate', eta_class: null },
      }),
      etag: '"2"',
      retryAfterSeconds: null,
    });
    await open(`${BASE}?run=${RUN}`, {
      narrow: true,
      permissions: ['authoring:read', 'authoring:generate', 'authoring:write'],
    });
    expect(find('[data-draft="checklist_item:c1"]')).not.toBeNull();
    expect(find('[data-accept-bar]')).toBeNull();
    expect(find('[data-accept]')).toBeNull();
    expect(find('[role="checkbox"]')).toBeNull();
  });
});
