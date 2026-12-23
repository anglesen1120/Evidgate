import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { GenerationEstimateResponse, NodeDto } from '@evidgate/sdk';

import { AiSettingsDataService } from '../../../core/data/ai-settings-data.service';
import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { AuthoringDataService } from '../authoring-data.service';
import { apiFailure, detailWith, narrowStub, PROJECT, RUN } from './generation-stages.testing';
import { BLOCKING_TEXT } from './generation-messages';
import { GenerationPage } from './generation.page';

const BASE = `/orgs/org-1/projects/${PROJECT}/generation`;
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
      }),
      etag: '"2"',
      retryAfterSeconds: null,
    });
    await open(`${BASE}?run=${RUN}`);
    expect(find('[data-outcome-code]')?.textContent?.trim()).toBe('timeout');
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
});
