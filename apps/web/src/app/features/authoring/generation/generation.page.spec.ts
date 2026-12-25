import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { GenerationEstimateResponse, NodeDto } from '@evidgate/sdk';

import { AiCreditDataService } from '../../../core/data/ai-credit-data.service';
import { AiSettingsDataService } from '../../../core/data/ai-settings-data.service';
import { AuthoringAttachmentDataService } from '../../../core/data/authoring-attachment-data.service';
import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { RoleProfilesDataService } from '../../../core/data/role-profiles-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { AuthoringDataService } from '../authoring-data.service';
import { attachmentStub } from './generation-attachment.testing';
import {
  apiFailure,
  checklistItem,
  detailWith,
  narrowStub,
  outputRef,
  PROJECT,
  RUN,
} from './generation-stages.testing';
import {
  customProfile,
  roleProfilesStub,
  type RoleProfilesStub,
} from './generation-profile.testing';
import { BLOCKING_TEXT } from './generation-messages';
import { REFUSAL_CASES } from './generation-refusals.testing';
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
    options: {
      permissions?: readonly string[];
      narrow?: boolean;
      profiles?: RoleProfilesStub;
    } = {},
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
        { provide: RoleProfilesDataService, useValue: options.profiles ?? roleProfilesStub() },
        { provide: AuthoringAttachmentDataService, useValue: attachmentStub() },
        {
          provide: AuthoringDataService,
          useValue: { listTree: () => Promise.resolve({ items: [NODE], next_cursor: null }) },
        },
        { provide: AiCreditDataService, useValue: { read: vi.fn() } },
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

  it('sends the chosen profile and note, kept out of storage and URL, then clears the note', async () => {
    await open(`${BASE}?node=node-1`, { profiles: roleProfilesStub([customProfile()]) });
    await type('A shopper can pay with a saved card.');
    await click('[data-generation-analyse]');
    await click('#generation-profile');
    const option = [...document.querySelectorAll<HTMLElement>('[role="option"]')].find((item) =>
      item.textContent?.includes('Web QA'),
    );
    option!.click();
    await settle();
    expect(find('[data-estimate-cost]')).toBeNull();
    const note = find('[data-generation-run-note]') as HTMLTextAreaElement;
    note.value = 'Cover the declined-card path';
    note.dispatchEvent(new Event('input'));
    await settle();
    await click('[data-generation-reestimate]');
    expect(find('[data-estimate-run-note]')).not.toBeNull();
    await click('[data-generation-generate]');
    await click('[data-preflight-confirm]');
    expect(data.create.mock.calls[0]?.[1]).toMatchObject({
      role_profile_ref: { profile_id: 'profile-1', version_no: 2, source: 'custom' },
      run_note: 'Cover the declined-card path',
    });
    const stored = JSON.stringify([{ ...localStorage }, { ...sessionStorage }]);
    expect(stored).not.toContain('declined-card');
    expect(TestBed.inject(Router).url).not.toContain('declined');
    await click('[data-stage-tab="estimate"]');
    expect((find('[data-generation-run-note]') as HTMLTextAreaElement).value).toBe('');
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
    ['balance_unavailable', { credits_available_micro: null, cap_blocked: true }],
    ['credits_exhausted', { credits_available_micro: 0, cap_blocked: true }],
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

  it.each(['empty_input', 'secret_value_detected', 'size_limit_exceeded'] as const)(
    'shows only the catalogued sentence for the intake refusal %s',
    async (reason) => {
      data.createIntake.mockRejectedValue(
        apiFailure({
          kind: 'validation',
          status: 422,
          code: 'request_invalid',
          retryable: false,
          details: [{ path: '/text', reason }],
        }),
      );
      await analyse();
      const lines = find('[data-generation-blocked]')!.querySelectorAll('p');
      expect([...lines].map((line) => line.textContent?.trim())).toEqual([
        BLOCKING_TEXT[reason].en,
      ]);
    },
  );

  it('says a burst limit as a wait, with the retry held back', async () => {
    data.estimate.mockRejectedValue(
      apiFailure({
        kind: 'rate_limited',
        status: 429,
        code: 'rate_limited',
        retryAfterSeconds: 30,
      }),
    );
    await analyse();
    const blocked = find('[data-generation-blocked]');
    expect(blocked?.dataset['kind']).toBe('rate_limited');
    expect(blocked?.textContent).toContain(BLOCKING_TEXT.rate_limited.en);
    expect(find('app-retry-after')?.textContent).toContain('429');
    expect(find('app-retry-after')?.textContent).toContain('Retry after: 30 s');
    expect(find('app-retry-after button')).toHaveProperty('disabled', true);
  });

  it('keeps a retryable create disabled for the whole server wait', async () => {
    data.create.mockRejectedValue(apiFailure({ retryAfterSeconds: 30 }));
    await analyse();
    await click('[data-generation-generate]');
    await click('[data-preflight-confirm]');
    await click('[data-stage-tab="input"]');
    await click('[data-generation-analyse]');
    expect(find('app-retry-after button')).toHaveProperty('disabled', true);
    expect(find('app-retry-after')?.textContent).not.toContain('You can retry now');
    expect(find('[data-generation-generate]')).toBeNull();
    expect(data.estimate).toHaveBeenCalledTimes(1);
    expect(data.create).toHaveBeenCalledTimes(1);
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
      // A refusal about the profile must not send the member to edit the run input.
      expect(
        refusal.kind.startsWith('profile_') && blocked?.textContent?.includes('before sending'),
      ).toBeFalsy();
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
