import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { RoleProfileSummary, RolePromptTemplate } from '@evidgate/sdk';

import { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { RoleProfilesDataService } from '../../../core/data/role-profiles-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { GenerationFlowStore } from './generation-flow.store';
import { BLOCKING_TEXT } from './generation-messages';
import {
  customProfile,
  roleProfilesStub,
  seedTemplate,
  type RoleProfilesStub,
} from './generation-profile.testing';
import { GenerationRoleProfileComponent } from './generation-role-profile.component';
import { apiFailure, sessionStub } from './generation-stages.testing';

const ROWS = [
  customProfile(),
  customProfile({ id: 'profile-2', name: 'Cases only', allowed_output_kinds: ['test_case'] }),
  customProfile({ id: 'profile-3', name: 'Old voice', retired: true }),
];

describe('GenerationRoleProfileComponent', () => {
  provideLayoutTestStubs();
  const estimate = vi.fn<AuthoringGenerationDataService['estimate']>();
  let profiles: RoleProfilesStub;
  let flow: InstanceType<typeof GenerationFlowStore>;
  let fixture: ComponentFixture<GenerationRoleProfileComponent>;

  beforeEach(() => estimate.mockReset());

  async function render(
    options: {
      custom?: readonly RoleProfileSummary[];
      seeds?: readonly RolePromptTemplate[];
      permissions?: readonly string[];
      canGenerate?: boolean;
    } = {},
  ): Promise<void> {
    profiles = roleProfilesStub(options.custom ?? ROWS, options.seeds ?? [seedTemplate()]);
    await mount(options);
  }

  async function mount(
    options: { permissions?: readonly string[]; canGenerate?: boolean },
    waitStable = true,
  ): Promise<void> {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        GenerationFlowStore,
        {
          provide: AuthoringGenerationDataService,
          useValue: {
            estimate,
            createIntake: () =>
              Promise.resolve({ intake_id: 'i1', state: 'ready', caps: {}, version: 1 }),
          },
        },
        { provide: RoleProfilesDataService, useValue: profiles },
        {
          provide: SessionStore,
          useValue: sessionStub(options.permissions ?? ['authoring:read', 'authoring:generate']),
        },
      ],
    });
    flow = TestBed.inject(GenerationFlowStore);
    flow.configure({
      projectId: 'project-1',
      locale: 'en',
      canGenerate: options.canGenerate ?? true,
      narrow: false,
    });
    flow.setRequirement('Synthetic requirement');
    flow.setFeatureNode('node-1');
    fixture = TestBed.createComponent(GenerationRoleProfileComponent);
    fixture.componentRef.setInput('profilesRoute', ['/profiles']);
    // A pending catalogue read never lets the fixture become stable.
    if (waitStable) await settle();
    else fixture.detectChanges();
  }

  async function settle(): Promise<void> {
    for (let n = 0; n < 4; n += 1) {
      await new Promise((resolve) => setTimeout(resolve));
      await fixture.whenStable();
    }
  }

  function find<T extends HTMLElement = HTMLElement>(selector: string): T | null {
    return document.querySelector<T>(selector);
  }

  const trigger = (): HTMLButtonElement => find<HTMLButtonElement>('#generation-profile')!;
  const note = (): HTMLTextAreaElement => find<HTMLTextAreaElement>('[data-generation-run-note]')!;

  async function listOptions(): Promise<HTMLElement[]> {
    trigger().click();
    await settle();
    return [...document.querySelectorAll<HTMLElement>('[role="option"]')];
  }

  async function choose(label: string): Promise<void> {
    const option = (await listOptions()).find((item) => item.textContent?.includes(label));
    if (option === undefined) throw new Error(`no option ${label}`);
    option.click();
    await settle();
  }

  async function type(text: string): Promise<void> {
    note().value = text;
    note().dispatchEvent(new Event('input'));
    await settle();
  }

  it('lists the default, the allowed custom profiles and seeds, and marks a retired one', async () => {
    await render();
    const options = await listOptions();
    const texts = options.map((option) => option.textContent?.replace(/\s+/g, ' ').trim());
    expect(texts).toEqual([
      'Platform default prompt (no role profile)',
      'Web QA · v2 · Custom profile',
      'Old voice · v2 · Custom profile — retired, not usable for new runs',
      'QA engineer · v3 · Platform seed · Tiếng Việt',
    ]);
    expect(options[2]?.getAttribute('aria-disabled')).toBe('true');
    expect(flow.profile()).toBeNull();
  });

  it('pins the exact version and source shown, and returns to the default', async () => {
    await render();
    await choose('QA engineer');
    expect(flow.profile()?.ref).toEqual({ profile_id: 'tpl-1', version_no: 3, source: 'seed' });
    expect(trigger().textContent).toContain('QA engineer · v3 · Platform seed');
    await choose('Platform default prompt');
    expect(flow.profile()).toBeNull();
  });

  it('takes a note only with a role profile, and explains why not', async () => {
    await render();
    expect(note().disabled).toBe(true);
    expect(find('#generation-run-note-help')?.textContent).toContain('takes none');
    await choose('Web QA');
    expect(note().disabled).toBe(false);
    expect(note().hasAttribute('maxlength')).toBe(false);
  });

  it('keeps an over-limit note whole and ties the error to the field', async () => {
    await render();
    await choose('Web QA');
    const fits = `😀e\u0302\u0301${'z'.repeat(498)}`;
    await type(fits);
    expect(find('[data-generation-run-note-count]')?.textContent?.trim()).toBe('500 / 500');
    expect(note().getAttribute('aria-invalid')).toBeNull();
    await type(`${fits}z`);
    expect(find('[data-generation-run-note-count]')?.textContent?.trim()).toBe('501 / 500');
    expect(note().value).toBe(`${fits}z`);
    expect(note().getAttribute('aria-invalid')).toBe('true');
    expect(note().getAttribute('aria-describedby')).toContain('generation-run-note-error');
    expect(find('#generation-run-note-error')?.textContent).toContain(
      BLOCKING_TEXT.note_too_long.en,
    );
  });

  it('names a chosen profile that the changed output kind does not allow', async () => {
    await render();
    await choose('Web QA');
    flow.setOutputKind('test_case');
    await settle();
    expect(find('#generation-profile-error')?.textContent).toContain('does not allow');
    expect(trigger().getAttribute('aria-invalid')).toBe('true');
    expect(flow.profile()?.name).toBe('Web QA');
  });

  it.each([
    ['secret_value_detected', 'note_secret'],
    ['redaction_blocked', 'note_redaction'],
    ['invalid_text', 'note_invalid_text'],
  ] as const)('shows a %s refusal at the note and keeps the text', async (reason, kind) => {
    await render();
    await choose('Web QA');
    await type('Synthetic note');
    estimate.mockRejectedValueOnce(
      apiFailure({
        kind: 'validation',
        status: 422,
        code: 'request_invalid',
        retryable: false,
        details: [{ path: '/run_note', reason }],
      }),
    );
    await flow.prepare();
    await settle();
    expect(find('#generation-run-note-error')?.textContent).toContain(BLOCKING_TEXT[kind].en);
    expect(note().value).toBe('Synthetic note');
  });

  it('shows that the catalogue is loading until it answers', async () => {
    profiles = roleProfilesStub(ROWS, []);
    profiles.listAll.mockReturnValueOnce(new Promise(() => undefined));
    await mount({}, false);
    expect(find('app-request-state')).not.toBeNull();
    expect(find('[data-generation-profile-empty]')).toBeNull();
  });

  it('locks the choice on a narrow screen and says why', async () => {
    await render();
    flow.configure({ projectId: 'project-1', locale: 'en', canGenerate: true, narrow: true });
    await settle();
    expect(trigger().disabled).toBe(true);
    expect(find('[data-generation-profile-locked]')?.textContent).toContain('larger screen');
  });

  it('locks the choice while AI is not enabled for the organization', async () => {
    await render();
    estimate.mockResolvedValueOnce({
      model_tier: 'small',
      cache_hit: false,
      credit_cost_micro: 500,
      credits_available_micro: 1000,
      cap_blocked: false,
      opt_in: 'off',
      output_kind: 'checklist',
      output_schema_version: 'checklist.v1',
    });
    await flow.prepare();
    await settle();
    expect(trigger().disabled).toBe(true);
    expect(find('[data-generation-profile-locked]')?.textContent).toContain('AI is not enabled');
  });

  it('reloads the catalogue when the server says the profile is retired', async () => {
    await render();
    await choose('Web QA');
    estimate.mockRejectedValueOnce(
      apiFailure({
        kind: 'validation',
        status: 422,
        code: 'request_invalid',
        retryable: false,
        details: [{ path: '/role_profile_ref', reason: 'profile_retired' }],
      }),
    );
    await flow.prepare();
    await settle();
    expect(profiles.listAll).toHaveBeenCalledTimes(2);
    expect(find('#generation-profile-error')?.textContent).toContain(
      BLOCKING_TEXT.profile_retired.en,
    );
  });

  it('says when no profile allows the output kind and links to management', async () => {
    await render({ custom: [], seeds: [] });
    expect(find('[data-generation-profile-empty]')).not.toBeNull();
    expect(find('[data-generation-profile-manage]')?.getAttribute('href')).toBe('/profiles');
  });

  it('offers retry after the catalogue fails and then lists it', async () => {
    profiles = roleProfilesStub(ROWS, []);
    profiles.listAll.mockRejectedValueOnce(apiFailure());
    await mount({});
    const retry = find<HTMLButtonElement>('app-request-state button')!;
    retry.click();
    await settle();
    expect(find('app-request-state')).toBeNull();
    expect((await listOptions()).length).toBe(3);
  });

  it('locks the choice without permission to generate and says why', async () => {
    await render({ permissions: ['authoring:read'], canGenerate: false });
    expect(trigger().disabled).toBe(true);
    expect(note().disabled).toBe(true);
    expect(find('[data-generation-profile-locked]')?.textContent).toContain(
      'permission to generate test cases',
    );
  });

  it('keeps only the default without permission to read profiles', async () => {
    await render({ permissions: ['authoring:generate'] });
    expect(profiles.listAll).not.toHaveBeenCalled();
    expect(find('[data-generation-profile-unreadable]')).not.toBeNull();
    expect(find('[data-generation-profile-manage]')).toBeNull();
  });
});
