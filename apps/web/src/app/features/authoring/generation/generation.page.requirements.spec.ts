import { TestKey } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { GenerationEstimateResponse, NodeDto, RequirementListResponse } from '@evidgate/sdk';

import { AiCreditDataService } from '../../../core/data/ai-credit-data.service';
import { AiSettingsDataService } from '../../../core/data/ai-settings-data.service';
import { AuthoringAttachmentDataService } from '../../../core/data/authoring-attachment-data.service';
import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { RoleProfilesDataService } from '../../../core/data/role-profiles-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { AuthoringDataService } from '../authoring-data.service';
import { attachmentStub } from './generation-attachment.testing';
import { roleProfilesStub } from './generation-profile.testing';
import { deferred } from './generation.testing';
import {
  checkboxOf,
  GenerationScreenHarness,
  requirementHead,
  requirementRow,
  requirementUuid,
} from './generation-requirements.testing';
import { apiFailure, detailWith, narrowStub, PROJECT, RUN } from './generation-stages.testing';
import { GenerationPage } from './generation.page';

const BASE = `/orgs/org-1/projects/${PROJECT}/generation`;
const PICKER = 'app-generation-requirement-picker';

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

const ESTIMATE: GenerationEstimateResponse = {
  model_tier: 'small',
  cache_hit: false,
  credit_cost_micro: 500_000,
  credits_available_micro: 2_000_000,
  cap_blocked: false,
  opt_in: 'on',
  output_kind: 'checklist',
  output_schema_version: 'checklist.v1',
};

describe('GenerationPage with saved requirements', () => {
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
  const requirements = {
    listRequirements: vi.fn<RequirementsDataService['listRequirements']>(),
    getRequirement: vi.fn<RequirementsDataService['getRequirement']>(),
  };
  let harness: RouterTestingHarness;
  let screen: GenerationScreenHarness;

  beforeEach(() => {
    vi.resetAllMocks();
    data.estimate.mockResolvedValue(ESTIMATE);
    data.create.mockResolvedValue({
      generation_id: RUN,
      state: 'queued',
      model_tier: 'small',
      cache_hit: false,
      credit_cost_micro: 500_000,
    });
    data.read.mockResolvedValue({
      detail: detailWith([], { state: 'queued', outcome_code: null }),
      etag: '"1"',
      retryAfterSeconds: null,
    });
    data.listChecklistItems.mockResolvedValue({ items: [], complete: true });
    requirements.listRequirements.mockResolvedValue({
      items: [requirementRow(1), requirementRow(2), requirementRow(3)],
      next_cursor: null,
    });
    requirements.getRequirement.mockImplementation((_project, id) =>
      Promise.resolve(requirementHead(Number.parseInt(id.slice(-12), 16))),
    );
  });

  async function settle(): Promise<void> {
    for (let n = 0; n < 5; n += 1) {
      await new Promise((resolve) => setTimeout(resolve));
      await harness.fixture.whenStable();
    }
  }

  async function open(
    url = `${BASE}?node=node-1`,
    permissions: readonly string[] = ['authoring:read', 'authoring:generate'],
  ): Promise<void> {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'orgs/:orgId/projects/:projectId/generation', component: GenerationPage },
        ]),
        { provide: AuthoringGenerationDataService, useValue: data },
        { provide: RequirementsDataService, useValue: requirements },
        { provide: RoleProfilesDataService, useValue: roleProfilesStub() },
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
        { provide: NarrowMutationPolicy, useValue: narrowStub(false) },
      ],
    });
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url, GenerationPage);
    await settle();
    screen = await TestbedHarnessEnvironment.loader(harness.fixture).getHarness(
      GenerationScreenHarness,
    );
  }

  async function click(selector: string): Promise<void> {
    await screen.click(selector);
    await settle();
  }

  async function pick(...numbers: number[]): Promise<void> {
    await click('[data-requirement-toggle]');
    for (const n of numbers) await click(checkboxOf(n));
  }

  async function send(): Promise<void> {
    await click('[data-generation-generate]');
    await click('[data-preflight-confirm]');
  }

  it('sends exactly the picked requirements and names the versions the run was made from', async () => {
    data.read.mockResolvedValue({
      detail: detailWith([], {
        requirements: [
          { label: 'R1', requirement_id: requirementUuid(1), version_id: 'v', version_no: 7 },
        ],
      }),
      etag: '"1"',
      retryAfterSeconds: null,
    });
    await open(BASE);
    await pick(1, 2, 3);
    await click(checkboxOf(2));
    await click('[data-generation-analyse]');
    await send();

    const body = data.create.mock.calls[0]?.[1];
    expect(body?.requirement_ids).toEqual([requirementUuid(1), requirementUuid(3)]);
    expect(body?.intake_id).toBeUndefined();
    expect(body?.feature_node_id).toBe('node-1');
    expect(data.createIntake).not.toHaveBeenCalled();
    const pin = `[data-requirement-pin="${requirementUuid(1)}"]`;
    expect(await screen.text(pin)).toContain('Requirement 1');
    expect(await screen.text(pin)).toContain('Version 7');
    expect(await screen.attribute(`${pin} a`, 'href')).toBe(
      `/orgs/org-1/projects/${PROJECT}/authoring/requirements/${requirementUuid(1)}`,
    );
  });

  it('holds the send when a picked requirement moved, until Generate is pressed again', async () => {
    await open();
    await pick(1);
    await click('[data-generation-analyse]');
    requirements.getRequirement.mockResolvedValue(requirementHead(1, 2));
    await send();

    expect(data.create).not.toHaveBeenCalled();
    expect(await screen.text('[data-requirements-moved]')).toContain('version 1 is now version 2');
    expect(data.estimate).toHaveBeenCalledTimes(2);
    await send();
    expect(data.create).toHaveBeenCalledTimes(1);
    expect(data.create.mock.calls[0]?.[1].requirement_ids).toEqual([requirementUuid(1)]);
  });

  it('keeps the create key for the same versions and takes a new one once one moved', async () => {
    const lost = apiFailure({ kind: 'network', status: 0, code: 'network', retryable: true });
    data.create.mockRejectedValueOnce(lost).mockRejectedValueOnce(lost);
    await open();
    await pick(1);
    await click('[data-generation-analyse]');
    await send();
    await click('app-request-state button');
    requirements.getRequirement.mockResolvedValue(requirementHead(1, 2));
    await click('app-request-state button');
    await send();

    const keys = data.create.mock.calls.map((call) => call[2]);
    expect(keys).toHaveLength(3);
    expect(keys[1]).toBe(keys[0]);
    expect(keys[2]).not.toBe(keys[0]);
  });

  it('blocks a requirement that is gone until the person removes it', async () => {
    await open();
    await pick(1);
    await click('[data-generation-analyse]');
    requirements.getRequirement.mockRejectedValue(
      apiFailure({ kind: 'not_found', status: 404, code: 'not_found', retryable: false }),
    );
    await send();

    expect(data.create).not.toHaveBeenCalled();
    expect(await screen.text('[data-requirements-moved]')).toContain('no longer available');
    expect(await screen.text('[data-generation-blocked-subject]')).toBe('Requirement 1');
    await click('[data-generation-back]');
    expect(await screen.text('[data-requirement-refusal]')).toContain('Requirement 1');
    await click('[data-requirement-remove]');
    expect(await screen.exists('[data-requirement-refusal]')).toBe(false);
    expect(await screen.text('[data-requirement-count]')).toContain('Chosen: 0');
  });

  it('puts a server refusal in plain words on the requirement it names', async () => {
    data.estimate.mockRejectedValue(
      apiFailure({
        kind: 'validation',
        status: 422,
        code: 'request_invalid',
        retryable: false,
        details: [{ path: '/requirement_ids/1', reason: 'requirement_not_found' }],
      }),
    );
    await open();
    await pick(1, 2);
    await click('[data-generation-analyse]');

    expect(await screen.text('[data-generation-blocked-subject]')).toBe('Requirement 2');
    await click('[data-generation-back]');
    const refusal = await screen.text('[data-requirement-refusal]');
    expect(refusal).toContain('no longer exists or cannot be read');
    expect(refusal).toContain('Requirement 2');
  });

  it('says the estimated credits are a ceiling', async () => {
    await open();
    await pick(1);
    await click('[data-generation-analyse]');

    const shown = await screen.pageText();
    expect(shown).toContain('Estimated AI credits, at most');
    expect(shown).toContain('At most, in AI credits, for the current input');
  });

  it('arrives with the linked requirement chosen', async () => {
    await open(`${BASE}?requirement=${requirementUuid(2)}`);

    expect(await screen.text(`[data-picked-requirement="${requirementUuid(2)}"]`)).toContain(
      'Requirement 2',
    );
    expect(await screen.count('[data-picked-requirement]')).toBe(1);
    expect(requirements.listRequirements).not.toHaveBeenCalled();
  });

  it('says a linked requirement was not found and chooses nothing', async () => {
    requirements.getRequirement.mockRejectedValue(
      apiFailure({ kind: 'not_found', status: 404, code: 'not_found', retryable: false }),
    );
    await open(`${BASE}?requirement=${requirementUuid(9)}`);

    expect(await screen.text('[data-requirement-link="missing"]')).toContain('was not found');
    expect(await screen.count('[data-picked-requirement]')).toBe(0);
  });

  it('retries a linked read that failed', async () => {
    requirements.getRequirement.mockRejectedValueOnce(apiFailure());
    await open(`${BASE}?requirement=${requirementUuid(1)}`);
    expect(await screen.count('[data-picked-requirement]')).toBe(0);

    await click('[data-requirement-link="failed"] button');
    expect(await screen.count('[data-picked-requirement]')).toBe(1);
  });

  it('offers no requirements and reads none without authoring:read', async () => {
    await open(`${BASE}?node=node-1&requirement=${requirementUuid(1)}`, ['authoring:generate']);

    expect(await screen.exists(PICKER)).toBe(false);
    expect(requirements.getRequirement).not.toHaveBeenCalled();
  });

  it('shows loading, then an empty project', async () => {
    const page = deferred<RequirementListResponse>();
    requirements.listRequirements.mockReturnValue(page.promise);
    await open();
    await click('[data-requirement-toggle]');
    expect(await screen.exists(`${PICKER} app-loading-pattern`)).toBe(true);

    page.resolve({ items: [], next_cursor: null });
    await settle();
    expect(await screen.text(`${PICKER} app-empty-pattern`)).toContain('No saved requirements');
  });

  it('searches loaded pages only and says so while more remain', async () => {
    requirements.listRequirements
      .mockResolvedValueOnce({ items: [requirementRow(1, 1, 'Card payment')], next_cursor: 'c1' })
      .mockResolvedValueOnce({ items: [requirementRow(2, 1, 'Refund')], next_cursor: null });
    await open();
    await click('[data-requirement-toggle]');
    await screen.type('#generation-requirement-search', 'refund');
    await settle();

    expect(await screen.exists('[data-requirement-no-match]')).toBe(true);
    expect(await screen.text('[data-requirement-partial]')).toContain('only the 1 loaded');
    await click('[data-requirement-more]');
    expect(requirements.listRequirements.mock.calls[1]?.[1]).toEqual({ limit: 50, cursor: 'c1' });
    expect(await screen.exists(checkboxOf(2))).toBe(true);
    expect(await screen.exists('[data-requirement-no-match]')).toBe(false);
    expect(await screen.exists('[data-requirement-partial]')).toBe(false);
  });

  it.each([
    ['unauthenticated', 401, 'app-error-pattern'],
    ['forbidden', 403, 'app-forbidden-pattern'],
    ['network', 0, 'app-error-pattern'],
  ] as const)('shows the %s state of the list', async (kind, status, pattern) => {
    requirements.listRequirements.mockRejectedValue(
      apiFailure({ kind, status, code: kind, retryable: kind === 'network' }),
    );
    await open();
    await click('[data-requirement-toggle]');

    expect(await screen.exists(`${PICKER} ${pattern}`)).toBe(true);
  });

  it('waits out a rate limit before the list can be asked again', async () => {
    requirements.listRequirements.mockRejectedValue(
      apiFailure({
        kind: 'rate_limited',
        status: 429,
        code: 'rate_limited',
        retryAfterSeconds: 30,
      }),
    );
    await open();
    await click('[data-requirement-toggle]');

    expect(await screen.disabled(`${PICKER} app-retry-after button`)).toBe(true);
    expect(requirements.listRequirements).toHaveBeenCalledTimes(1);
  });

  it('stops at twenty requirements and says so', async () => {
    requirements.listRequirements.mockResolvedValue({
      items: Array.from({ length: 21 }, (_, index) => requirementRow(index + 1)),
      next_cursor: null,
    });
    await open();
    await pick(...Array.from({ length: 20 }, (_, index) => index + 1));

    expect(await screen.disabled(checkboxOf(21))).toBe(true);
    expect(await screen.disabled(checkboxOf(20))).toBe(false);
    expect(await screen.exists('[data-requirement-full]')).toBe(true);
    expect(await screen.text('[data-requirement-count]')).toContain('Chosen: 20 of at most 20');
  });

  it('works from the keyboard and keeps focus in the list', async () => {
    await open();
    await pick(1, 2);
    await screen.press('#generation-requirement-search', TestKey.ENTER);
    await settle();
    expect(data.estimate).not.toHaveBeenCalled();

    await screen.press('#generation-requirement-search', TestKey.ESCAPE);
    await settle();
    expect(await screen.attribute('[data-requirement-toggle]', 'aria-expanded')).toBe('false');
    expect(await screen.focused('[data-requirement-toggle]')).toBe(true);

    await click(`[data-picked-requirement="${requirementUuid(1)}"] [data-requirement-remove]`);
    expect(
      await screen.focused(
        `[data-picked-requirement="${requirementUuid(2)}"] [data-requirement-remove]`,
      ),
    ).toBe(true);
  });

  it('shows no permission code on the estimate', async () => {
    await open();
    await pick(1);
    await click('[data-generation-analyse]');

    const shown = await screen.pageText();
    expect(shown).toContain('Permission to generate is granted.');
    expect(shown).not.toContain('authoring:');
  });

  it('shows no permission code without the read permission', async () => {
    await open(`${BASE}?node=node-1`, ['authoring:generate']);
    await screen.type('textarea', 'A shopper can pay with a saved card.');
    await settle();
    await click('[data-generation-analyse]');

    const shown = await screen.pageText();
    expect(shown).toContain('permission to view test content');
    expect(shown).not.toContain('authoring:');
  });
});
