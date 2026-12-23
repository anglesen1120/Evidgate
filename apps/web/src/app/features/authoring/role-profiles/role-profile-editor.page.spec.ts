import { Location } from '@angular/common';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { convertToParamMap } from '@angular/router';
import { firstValueFrom, Subject } from 'rxjs';

import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { RoleProfileEditorPage } from './role-profile-editor.page';
import {
  HEAD,
  refusal,
  setupRoleProfiles,
  VERSION_ONE,
  type RoleProfilesSetup,
} from './role-profiles.page.testing';
import { RoleProfileEditorHarness } from './role-profiles.testing';

provideLayoutTestStubs();

/** One astral emoji and one letter that NFC composes from two code points, then filler. */
const textOfLength = (length: number): string => `\u{1F600}e\u0301${'z'.repeat(length - 2)}`;

const conflict = () =>
  refusal('precondition_failed', {
    status: 412,
    details: [{ path: 'version', reason: '3' }],
  });

const invalid = (path: string, reason: string) =>
  refusal('validation', { status: 422, details: [{ path, reason }] });

describe('RoleProfileEditorPage', () => {
  let setup: RoleProfilesSetup;
  let harness: RoleProfileEditorHarness;
  let fixture: ComponentFixture<RoleProfileEditorPage>;

  afterEach(() => TestBed.resetTestingModule());

  /** `null` opens the route that creates a profile. */
  async function open(profileId: string | null = HEAD.id): Promise<void> {
    setup = setupRoleProfiles(profileId ? { profileId } : {});
    await mount();
  }

  async function mount(): Promise<void> {
    ({ fixture, harness } = await setup.mount(RoleProfileEditorPage, RoleProfileEditorHarness));
  }

  const savedKeys = () => setup.data.save.mock.calls.map((call) => call[4] as string);

  describe.each([
    ['role-name', 'name', 80],
    ['role-description', 'description', 300],
    ['role-instructions', 'style_instructions', 1500],
  ] as const)('the %s limit', (id, member, limit) => {
    it.each([limit - 1, limit])(
      'accepts %i code points and sends them composed',
      async (length) => {
        await open();

        await harness.fill(id, textOfLength(length));
        expect(await harness.textOf(`[data-role-counter="${member}"]`)).toContain(
          `${length} / ${limit}`,
        );
        await harness.submit();

        const body: unknown = setup.data.save.mock.calls[0]?.[2];
        expect(body).toMatchObject({
          content: { [member]: textOfLength(length).normalize('NFC') },
        });
      },
    );

    it('keeps one code point too many, explains it and sends nothing', async () => {
      await open();
      const value = textOfLength(limit + 1);

      await harness.fill(id, value);
      await harness.submit();

      expect(await harness.value(id)).toBe(value);
      expect(await harness.textOf(`#${id}-error`)).toContain('too long');
      expect(setup.data.save).not.toHaveBeenCalled();
    });
  });

  it('announces a limit only when it is crossed, and not while composing', async () => {
    await open();
    const status = () => harness.textOf('[data-role-limit-status]');

    await harness.compose('role-name', true);
    await harness.fill('role-name', 'z'.repeat(81));
    expect(await status()).toBe('');
    await harness.compose('role-name', false);
    expect(await status()).toContain('limit exceeded');

    await harness.fill('role-name', 'z'.repeat(82));
    expect(await status()).toContain('limit exceeded');
    await harness.fill('role-name', 'z'.repeat(79));
    expect(await status()).toContain('Within');
  });

  it('saves on top of the loaded version and announces the next one once read back', async () => {
    await open();
    setup.data.read.mockResolvedValue({ ...HEAD, version_no: 3 });

    await harness.fill('role-name', '  Renamed  ');
    await harness.fill('role-reason', 'Clearer name');
    await harness.submit();

    expect(setup.data.save).toHaveBeenCalledWith(
      'p1',
      HEAD.id,
      {
        content: { ...HEAD.content, name: 'Renamed' },
        retired: false,
        reason: 'Clearer name',
      },
      2,
      expect.any(String),
    );
    expect(await harness.textOf('[data-role-status]')).toContain('Saved as version 3');
    expect(await harness.textOf('[data-role-meta="version"]')).toContain('3');
    expect(await harness.value('role-reason')).toBe('');
  });

  it('says nothing changed when the server appends no version', async () => {
    await open();
    setup.data.save.mockResolvedValue({
      receipt: { id: HEAD.id, version_no: 2, content_hash: HEAD.content_hash },
      appended: false,
    });

    await harness.submit();

    expect(await harness.textOf('[data-role-status]')).toContain('No changes');
    expect(setup.data.read).toHaveBeenCalledTimes(1);
  });

  it('reuses the key after a lost answer and mints a new one for changed text', async () => {
    await open();
    setup.data.save.mockRejectedValue(refusal('network', { retryable: true }));

    await harness.fill('role-name', 'Renamed');
    await harness.submit();
    await harness.submit();
    await harness.fill('role-name', 'Renamed again');
    await harness.submit();

    const [first, retried, changed] = savedKeys();
    expect(retried).toBe(first);
    expect(changed).not.toBe(first);
    expect(await harness.value('role-name')).toBe('Renamed again');
  });

  it('keeps the whole draft through a conflict until the reader asks for the current one', async () => {
    await open();
    setup.data.save.mockRejectedValue(conflict());
    const current = {
      ...HEAD,
      version_no: 3,
      content: { ...HEAD.content, name: 'Renamed elsewhere' },
    };
    await harness.fill('role-name', 'My name');
    await harness.fill('role-instructions', 'My instructions');
    await harness.fill('role-reason', 'My reason');
    setup.data.read.mockResolvedValue(current);

    await harness.submit();
    expect(await harness.outsideText('app-conflict-dialog, hlm-dialog-content')).toContain(
      'Renamed elsewhere',
    );
    await harness.clickOutside('hlm-dialog-content button', 'Keep editing');

    expect(await harness.attribute('[data-role-conflict-notice] p', 'role')).toBe('status');
    expect(await harness.value('role-name')).toBe('My name');
    expect(await harness.value('role-instructions')).toBe('My instructions');
    expect(await harness.value('role-reason')).toBe('My reason');
    expect(setup.data.save).toHaveBeenCalledTimes(1);

    await harness.click('[data-role-review-conflict]');
    await harness.clickOutside('hlm-dialog-content button', 'Reload current');

    expect(await harness.value('role-name')).toBe('Renamed elsewhere');
    expect(await harness.count('[data-role-conflict-notice]')).toBe(0);
  });

  it.each([
    ['/content/style_instructions', 'secret_value_detected', 'role-instructions', 'secret'],
    ['/content/name', 'invalid_text', 'role-name', 'hidden formatting'],
    ['/reason', 'secret_value_detected', 'role-reason', 'secret'],
  ])(
    'shows the refusal of %s (%s) on its field and keeps the draft',
    async (path, reason, id, copy) => {
      await open();
      setup.data.save.mockRejectedValue(invalid(path, reason));
      await harness.fill('role-instructions', 'Kept instructions');

      await harness.submit();

      expect(await harness.textOf(`#${id}-error`)).toContain(copy);
      expect(await harness.value('role-instructions')).toBe('Kept instructions');
    },
  );

  it('shows a refusal that names no field as a form problem', async () => {
    await open();
    setup.data.save.mockRejectedValue(invalid('/content', 'profile_quota_exceeded'));

    await harness.submit();

    expect(await harness.textOf('[data-role-form-problem]')).toContain('Profile limit reached');
  });

  it('holds Save for the served wait and keeps the draft when the server is busy', async () => {
    await open();
    setup.data.save.mockRejectedValue(
      refusal('unavailable', { status: 503, retryable: true, retryAfterSeconds: 30 }),
    );
    await harness.fill('role-name', 'Renamed');

    await harness.submit();

    expect(await harness.attribute('[data-role-save]', 'aria-disabled')).toBe('true');
    expect(await harness.disabled('[data-role-save]')).toBe(false);
    await harness.submit();
    expect(setup.data.save).toHaveBeenCalledTimes(1);
    expect(await harness.value('role-name')).toBe('Renamed');
    expect(await harness.count('[data-role-save-error]')).toBe(1);
  });

  it('is readable but not writable without project:write', async () => {
    setup = setupRoleProfiles({ profileId: HEAD.id });
    setup.writable.set(false);
    await mount();

    for (const id of ['role-name', 'role-description', 'role-instructions', 'role-reason']) {
      expect(await harness.readOnly(id), id).toBe(true);
    }
    expect(await harness.disabled('[data-role-save]')).toBe(true);
    expect(await harness.textOf('[data-role-denied]')).toContain('project:write');
    expect(await harness.count('[data-role-retire]')).toBe(0);
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('[data-role-denied] ~ div #role-name')).not.toBeNull();
  });

  it('marks the required fields, and an unchosen language as invalid', async () => {
    await open(null);

    await harness.submit();

    expect(await harness.attribute('#role-language', 'aria-invalid')).toBe('true');
    for (const named of ['label[for="role-name"]', 'label[for="role-language"]', 'legend']) {
      expect(await harness.textOf(named), named).toContain('(required)');
    }
    for (const id of ['role-description', 'role-instructions', 'role-reason']) {
      expect(await harness.textOf(`label[for="${id}"]`), id).not.toContain('(');
    }
  });

  it.each([true, false])('shows beside the title whether it is retired (%s)', async (retired) => {
    setup = setupRoleProfiles({ profileId: HEAD.id });
    setup.data.read.mockResolvedValue({ ...HEAD, retired });

    await mount();

    expect(await harness.count('app-page-header [data-role-retired-badge]')).toBe(retired ? 1 : 0);
  });

  it('shows stored content only on a narrow screen and keeps the unsaved draft', async () => {
    await open();
    await harness.fill('role-name', 'Unsaved name');

    setup.narrow.set(true);
    await fixture.whenStable();

    expect(await harness.count('[data-role-form]')).toBe(0);
    expect(await harness.count('[data-role-retire]')).toBe(0);
    expect(await harness.textOf('[data-role-fact="name"]')).toContain(HEAD.content.name);
    expect(await harness.count('[data-role-draft-retained]')).toBe(1);

    setup.narrow.set(false);
    await fixture.whenStable();

    expect(await harness.value('role-name')).toBe('Unsaved name');
  });

  it('asks before leaving with unsaved text and leaves a clean editor at once', async () => {
    await open();
    const page = fixture.componentInstance;
    await expect(page.confirmLeave()).resolves.toBe(true);

    await harness.fill('role-reason', 'Half-typed');
    const unload = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(unload);
    expect(unload.defaultPrevented).toBe(true);

    const stay = page.confirmLeave();
    await fixture.whenStable();
    await harness.clickOutside('[data-leave-cancel]');
    await expect(stay).resolves.toBe(false);

    const leave = page.confirmLeave();
    await fixture.whenStable();
    await harness.clickOutside('[data-leave-discard]');
    await expect(leave).resolves.toBe(true);
  });

  it('keeps the draft and asks while a scope switch is being decided, then returns', async () => {
    await open();
    await harness.fill('role-name', 'Unsaved name');

    for (const published of [null, { id: 'p2' }]) {
      setup.project.set(published);
      await fixture.whenStable();
      await harness.submit();
      const stay = fixture.componentInstance.confirmLeave();
      await fixture.whenStable();
      expect(await harness.count('[data-role-denied]')).toBe(0);
      await harness.clickOutside('[data-leave-cancel]');
      await expect(stay).resolves.toBe(false);
      expect(await harness.value('role-name')).toBe('Unsaved name');
      expect(setup.resolveScope).toHaveBeenLastCalledWith('o1', 'p1');
    }
    expect(setup.data.read).toHaveBeenCalledTimes(1);
    expect(setup.data.save).not.toHaveBeenCalled();

    await harness.submit();
    expect(setup.data.save.mock.calls[0]?.[0]).toBe('p1');
  });

  it("drops one project's new-profile draft when the router reuses it for another", async () => {
    await open(null);
    await harness.fill('role-name', 'Draft of p1');

    setup.project.set({ id: 'p2' });
    setup.paramMap.next(convertToParamMap({ orgId: 'o1', projectId: 'p2' }));
    await fixture.whenStable();

    expect(await harness.value('role-name')).toBe('');
    await harness.fill('role-name', 'Profile of p2');
    await harness.click('#role-language');
    await harness.clickOutside('hlm-select-item', 'English');
    await harness.click('#role-kind-checklist');
    await harness.submit();
    expect(setup.data.create.mock.calls[0]?.[0]).toBe('p2');
  });

  it('opens a profile created after its form was removed, and never creates it twice', async () => {
    await open(null);
    const answer = new Subject<object>();
    setup.data.create.mockReturnValue(firstValueFrom(answer));
    await harness.fill('role-name', 'New profile');
    await harness.click('#role-language');
    await harness.clickOutside('hlm-select-item', 'English');
    await harness.click('#role-kind-checklist');
    await harness.submit();
    expect(setup.data.create).toHaveBeenCalledTimes(1);

    setup.narrow.set(true);
    await fixture.whenStable();
    answer.next({ id: 'created-profile', version_no: 1, content_hash: HEAD.content_hash });
    await vi.waitFor(() =>
      expect(setup.navigate).toHaveBeenCalledWith(
        ['/orgs', 'o1', 'projects', 'p1', 'ai-settings', 'role-profiles', 'created-profile'],
        { state: { created: true } },
      ),
    );

    setup.narrow.set(false);
    await fixture.whenStable();
    await harness.submit();
    expect(setup.data.create).toHaveBeenCalledTimes(1);
  });

  it('retires only after confirmation, sending the stored content unchanged', async () => {
    await open();

    await harness.click('[data-role-retire="retire"]');
    await harness.clickOutside('[data-role-retire-cancel]');
    expect(setup.data.save).not.toHaveBeenCalled();

    await harness.click('[data-role-retire="retire"]');
    await harness.clickOutside('[data-role-retire-confirm]');

    expect(setup.data.save).toHaveBeenCalledWith(
      'p1',
      HEAD.id,
      { content: HEAD.content, retired: true },
      2,
      expect.any(String),
    );
  });

  it('will not retire over an unsaved edit', async () => {
    await open();

    await harness.fill('role-name', 'Unsaved');

    expect(await harness.disabled('[data-role-retire="retire"]')).toBe(true);
    expect(await harness.text()).toContain('Save or discard your changes first');
  });

  it('creates a profile with the chosen language and kinds, reusing the key on retry', async () => {
    await open(null);
    setup.data.create.mockRejectedValueOnce(refusal('network', { retryable: true }));

    await harness.submit();
    expect(setup.data.create).not.toHaveBeenCalled();
    expect(await harness.count('#role-name-error')).toBe(1);
    expect(await harness.count('#role-language-error')).toBe(1);
    expect(await harness.count('#role-kinds-error')).toBe(1);

    await harness.fill('role-name', 'New profile');
    await harness.click('#role-language');
    await harness.clickOutside('hlm-select-item', 'English');
    await harness.click('#role-kind-test_case');
    await harness.click('#role-kind-checklist');
    await harness.submit();
    await harness.submit();

    const [first, second] = setup.data.create.mock.calls;
    expect(second).toEqual(first);
    expect(first?.[1]).toEqual({
      content: {
        name: 'New profile',
        description: '',
        language: 'en',
        style_instructions: '',
        allowed_output_kinds: ['checklist', 'test_case'],
      },
    });
    expect(setup.navigate).toHaveBeenCalledWith(
      ['/orgs', 'o1', 'projects', 'p1', 'ai-settings', 'role-profiles', 'created-profile'],
      { state: { created: true } },
    );
    await expect(fixture.componentInstance.confirmLeave()).resolves.toBe(true);
  });

  it.each([
    [1, 'Profile created as version 1.'],
    [2, ''],
  ])(
    'announces a creation only while the profile is still at version 1 (head %i)',
    async (version, copy) => {
      setup = setupRoleProfiles({ profileId: HEAD.id });
      setup.data.read.mockResolvedValue({ ...HEAD, version_no: version });
      vi.spyOn(TestBed.inject(Location), 'getState').mockReturnValue({ created: true });

      await mount();

      expect((await harness.textOf('[data-role-status]')).trim()).toBe(copy);
    },
  );

  it('lists versions, shows one read-only and compares two field by field', async () => {
    await open();
    await harness.click('[data-role-history-tab]');

    await harness.click('[data-role-version-view="1"]');
    expect(await harness.textOf('[data-role-version-detail]')).toContain(
      VERSION_ONE.content.style_instructions,
    );
    expect(await harness.count('[data-role-version-detail] textarea')).toBe(0);

    expect(await harness.disabled('[data-role-version-compare="1"]')).toBe(true);
    expect(await harness.attribute('[data-role-version-view="1"]', 'aria-pressed')).toBeNull();
    await harness.click('[data-role-version-select="2"]');
    expect(await harness.attribute('[data-role-version-select="2"]', 'aria-pressed')).toBe('true');
    await harness.click('[data-role-version-compare="1"]');

    expect(await harness.count('[data-role-diff] [data-diff-row]')).toBe(6);
    const diff = await harness.textOf('[data-role-diff]');
    expect(diff).toContain('Version 1');
    expect(diff).toContain('version 2');
  });

  it('shows the not-found state and no editor for an unknown profile', async () => {
    setup = setupRoleProfiles({ profileId: 'missing' });
    setup.data.read.mockRejectedValue(refusal('not_found', { status: 404 }));

    await mount();

    expect(await harness.count('app-request-state')).toBeGreaterThan(0);
    expect(await harness.count('[data-role-form]')).toBe(0);
  });
});
