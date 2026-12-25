import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { CreateIntakeResponse, NodeDto } from '@evidgate/sdk';

import { AiCreditDataService } from '../../../core/data/ai-credit-data.service';
import { AiSettingsDataService } from '../../../core/data/ai-settings-data.service';
import { AuthoringAttachmentDataService } from '../../../core/data/authoring-attachment-data.service';
import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { RoleProfilesDataService } from '../../../core/data/role-profiles-data.service';
import type { PresignedUploadOutcome } from '../../../core/http/presigned-upload';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { AuthoringDataService } from '../authoring-data.service';
import { ARTIFACT, attachmentStub, synthetic, view } from './generation-attachment.testing';
import { generationUploadGuard } from './generation-leave';
import { apiFailure, narrowStub, PROJECT } from './generation-stages.testing';
import { roleProfilesStub } from './generation-profile.testing';
import { GenerationPage } from './generation.page';
import { deferred } from './generation.testing';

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

describe('GenerationPage attachment', () => {
  provideLayoutTestStubs();
  const data = {
    createIntake: vi.fn<AuthoringGenerationDataService['createIntake']>(),
    getIntake: vi.fn<AuthoringGenerationDataService['getIntake']>(),
    estimate: vi.fn<AuthoringGenerationDataService['estimate']>(),
    create: vi.fn<AuthoringGenerationDataService['create']>(),
    listChecklistItems: vi.fn<AuthoringGenerationDataService['listChecklistItems']>(),
  };
  let attachments: ReturnType<typeof attachmentStub>;
  let harness: RouterTestingHarness;

  beforeEach(() => {
    vi.resetAllMocks();
    attachments = attachmentStub();
    data.createIntake.mockResolvedValue({
      intake_id: 'i1',
      state: 'ready',
      caps: {} as never,
      version: 1,
    });
    data.estimate.mockResolvedValue({
      model_tier: 'small',
      cache_hit: false,
      credit_cost_micro: 1,
      credits_available_micro: 10,
      cap_blocked: false,
      opt_in: 'on',
      output_kind: 'checklist',
      output_schema_version: 'checklist.v1',
    });
  });

  async function open(narrow = false): Promise<void> {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          {
            path: 'orgs/:orgId/projects/:projectId/generation',
            component: GenerationPage,
            canDeactivate: [generationUploadGuard],
          },
          { path: 'elsewhere', children: [] },
        ]),
        { provide: AuthoringGenerationDataService, useValue: data },
        { provide: RoleProfilesDataService, useValue: roleProfilesStub() },
        { provide: AuthoringAttachmentDataService, useValue: attachments },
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
            has: () => true,
          },
        },
        { provide: NarrowMutationPolicy, useValue: narrowStub(narrow) },
      ],
    });
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(`${BASE}?node=node-1`, GenerationPage);
    await settle();
  }

  async function settle(): Promise<void> {
    for (let n = 0; n < 6; n += 1) {
      await new Promise((resolve) => setTimeout(resolve));
      await harness.fixture.whenStable();
    }
  }

  const find = <T extends HTMLElement>(selector: string): T | null =>
    document.querySelector<T>(selector);
  const phase = (): string | null =>
    find('[data-generation-attachment]')?.getAttribute('data-phase') ?? null;

  async function pick(file: File): Promise<void> {
    const input = find<HTMLInputElement>('[data-attachment-input]')!;
    Object.defineProperty(input, 'files', { value: [file], configurable: true });
    input.dispatchEvent(new Event('change'));
    await settle();
  }

  async function click(selector: string): Promise<void> {
    const element = find(selector);
    if (element === null) throw new Error(`nothing matches ${selector}`);
    element.click();
    await settle();
  }

  /** The app is not stable while a navigation waits for its answer, so only turns are taken. */
  async function turns(): Promise<void> {
    for (let n = 0; n < 6; n += 1) {
      await new Promise((resolve) => setTimeout(resolve));
      harness.fixture.detectChanges();
    }
  }

  const announced = (): string => find('app-live-status')?.textContent.trim() ?? '';

  function sendingForever() {
    const answer = deferred<PresignedUploadOutcome>();
    attachments.send.mockImplementation((request) => {
      request.signal.addEventListener('abort', () => answer.resolve({ kind: 'aborted' }));
      return answer.promise;
    });
    return answer;
  }

  it('shows the server limits and sends an analysed document as the intake input', async () => {
    await open();
    expect(document.querySelectorAll('[data-attachment-limit]')).toHaveLength(2);
    await pick(synthetic());
    await vi.waitFor(() => expect(phase()).toBe('ready'));
    expect(find('[data-attachment-facts]')?.textContent).toContain('synthetic.pdf');

    await click('[data-generation-analyse]');
    expect(data.createIntake.mock.calls[0]?.[1]).toEqual({
      kind: 'pdf',
      feature_node_id: 'node-1',
      artifact_id: ARTIFACT,
    });
    expect(data.estimate).toHaveBeenCalledTimes(1);
  });

  it('names the failed extraction on the attachment and offers another file', async () => {
    data.createIntake.mockResolvedValue({
      intake_id: 'i2',
      state: 'received',
      caps: {} as never,
      version: 1,
    });
    data.getIntake.mockResolvedValue({
      intake_id: 'i2',
      kind: 'pdf',
      state: 'rejected',
      failure_code: 'encryption_unsupported',
    } as never);
    await open();
    await pick(synthetic());
    await vi.waitFor(() => expect(phase()).toBe('ready'));
    await click('[data-generation-analyse]');
    await vi.waitFor(() => expect(data.getIntake).toHaveBeenCalled(), { timeout: 4000 });
    await settle();
    await click('[data-stage-tab="input"]');
    expect(find('[data-attachment-extraction]')?.textContent).toContain('encryption_unsupported');
    await vi.waitFor(() => expect(announced()).toContain('Text extraction failed'));
    expect(find('[data-attachment-choose]')).not.toBeNull();
  });

  it('shows a blocked storage request as an error with retry and no progress left', async () => {
    attachments.send.mockResolvedValueOnce({ kind: 'blocked' });
    await open();
    await pick(synthetic());
    await vi.waitFor(() => expect(phase()).toBe('failed'));
    expect(find('[data-generation-attachment]')?.getAttribute('data-reason')).toBe(
      'storage_blocked',
    );
    expect(find('progress')).toBeNull();
    const failure = find('[data-attachment-problem] p')!.textContent.trim();
    await vi.waitFor(() => expect(announced()).toBe(failure));
    await click('[data-attachment-retry]');
    await vi.waitFor(() => expect(phase()).toBe('ready'));
    await vi.waitFor(() => expect(announced()).toContain('The document is ready.'));
  });

  it('keeps a refused file from being silently left out of the analysis', async () => {
    attachments.send.mockResolvedValue({ kind: 'blocked' });
    await open();
    await pick(synthetic());
    await vi.waitFor(() => expect(phase()).toBe('failed'));
    const field = find('#generation-attachment')!;
    await click('[data-generation-analyse]');
    expect(data.createIntake).not.toHaveBeenCalled();
    const described = field.getAttribute('aria-describedby')!.split(' ');
    expect(described).toHaveLength(2);
    const error = (): string => document.getElementById(described[1]!)?.textContent ?? '';
    expect(error()).toContain('The file is not ready. Try again or remove it.');
    // A refusal by the policy cannot be tried again.
    await pick(new File(['notes'], 'notes.txt', { type: 'text/plain' }));
    expect(error()).toContain('This file cannot be used.');
  });

  it('asks before removing the file and announces the removal', async () => {
    await open();
    await pick(synthetic());
    await vi.waitFor(() => expect(phase()).toBe('ready'));
    await click('[data-attachment-remove]');
    await click('[data-remove-keep]');
    await vi.waitFor(() => expect(find('[data-remove-dialog]')).toBeNull());
    expect(phase()).toBe('ready');
    await click('[data-attachment-remove]');
    await click('[data-remove-confirm]');
    await vi.waitFor(() => expect(phase()).toBe('empty'));
    await vi.waitFor(() => expect(announced()).toBe('The file was removed.'));
    const text = find<HTMLTextAreaElement>('#generation-requirement')!;
    text.value = 'Synthetic requirement';
    text.dispatchEvent(new Event('input'));
    await settle();
    expect(announced()).not.toContain('removed');
  });

  it('does not repeat a cancelled upload after the user moved to another step', async () => {
    sendingForever();
    await open();
    await pick(synthetic());
    await click('[data-attachment-cancel]');
    await vi.waitFor(() => expect(announced()).toBe('The upload was cancelled.'));
    await click('[data-stage-tab="estimate"]');
    await click('[data-stage-tab="input"]');
    expect(announced()).not.toContain('cancelled');
  });

  it('leaves quietly while the analysis is still being prepared', async () => {
    const intake = deferred<CreateIntakeResponse>();
    data.createIntake.mockReturnValue(intake.promise);
    await open();
    await pick(synthetic());
    await vi.waitFor(() => expect(phase()).toBe('ready'));
    find('[data-generation-analyse]')!.click();
    await turns();
    expect(await TestBed.inject(Router).navigateByUrl('/elsewhere')).toBe(true);
    intake.resolve({ intake_id: 'i1', state: 'ready', caps: {} as never, version: 1 });
    await settle();
  });

  it('blocks the analysis while the attachment is unsettled', async () => {
    attachments.read.mockResolvedValue(view({ state: 'uploaded', scan_state: 'pending' }));
    await open();
    await pick(synthetic());
    await click('[data-generation-analyse]');
    expect(data.createIntake).not.toHaveBeenCalled();
    expect(phase()).toBe('scanning');
    await click('[data-attachment-cancel]');
    await vi.waitFor(() => expect(phase()).toBe('empty'));
    expect(document.activeElement?.id).toBe('generation-attachment');
    await vi.waitFor(() => expect(announced()).toBe('The upload was cancelled.'));
  });

  it('asks before leaving during an upload and stays or leaves as answered', async () => {
    sendingForever();
    await open();
    await pick(synthetic());
    const unload = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(unload);
    expect(unload.defaultPrevented).toBe(true);

    const router = TestBed.inject(Router);
    let left = router.navigateByUrl('/elsewhere');
    await turns();
    find('[data-leave-stay]')!.click();
    expect(await left).toBe(false);
    expect(phase()).toBe('uploading');

    left = router.navigateByUrl('/elsewhere');
    await turns();
    find('[data-leave-confirm]')!.click();
    expect(await left).toBe(true);
    expect(attachments.send.mock.calls[0]?.[0].signal.aborted).toBe(true);
  });

  it('leaves without asking when nothing is being sent', async () => {
    await open();
    const unload = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(unload);
    expect(unload.defaultPrevented).toBe(false);
    expect(await TestBed.inject(Router).navigateByUrl('/elsewhere')).toBe(true);
  });

  it('offers no attachment control on a narrow screen', async () => {
    await open(true);
    expect(find('[data-attachment-choose]')).toBeNull();
    expect(find('[data-attachment-input]')).toBeNull();
    expect(attachments.uploadPolicy).not.toHaveBeenCalled();
  });

  it('shows the policy failure with a retry', async () => {
    attachments.uploadPolicy.mockRejectedValueOnce(apiFailure());
    await open();
    expect(find('[data-generation-attachment] app-request-state')?.textContent).toBeTruthy();
    expect(find<HTMLButtonElement>('[data-attachment-choose]')?.disabled).toBe(true);
  });
});
