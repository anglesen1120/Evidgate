import { TestBed, type ComponentFixture } from '@angular/core/testing';

import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { RoleProfileEditorPage } from './role-profile-editor.page';
import { HEAD, setupRoleProfiles, type RoleProfilesSetup } from './role-profiles.page.testing';
import { RoleProfileEditorHarness } from './role-profiles.testing';

provideLayoutTestStubs();

describe('role profile editor after a failed return to its project', () => {
  let setup: RoleProfilesSetup;
  let harness: RoleProfileEditorHarness;
  let fixture: ComponentFixture<RoleProfileEditorPage>;

  afterEach(() => TestBed.resetTestingModule());

  /** Unsaved text, a switch to another organization, Stay, and a read that fails on the way back. */
  async function loseScope(): Promise<void> {
    setup = setupRoleProfiles({ profileId: HEAD.id });
    ({ fixture, harness } = await setup.mount(RoleProfileEditorPage, RoleProfileEditorHarness));
    await harness.fill('role-name', 'Unsaved name');
    setup.resolveScope.mockImplementationOnce(() => {
      // The session clears its scope when a grant or project read fails.
      setup.project.set(null);
      return Promise.resolve('unavailable');
    });
    setup.project.set({ id: 'p2' });
    await fixture.whenStable();
    const stay = fixture.componentInstance.confirmLeave();
    await fixture.whenStable();
    await harness.clickOutside('[data-leave-cancel]');
    await expect(stay).resolves.toBe(false);
    await fixture.whenStable();
  }

  it('keeps the draft, says why, and sends no write', async () => {
    await loseScope();

    expect(await harness.value('role-name')).toBe('Unsaved name');
    expect(await harness.count('[data-role-scope-lost] [role="alert"]')).toBe(1);
    expect(await harness.attribute('[data-role-save]', 'aria-disabled')).toBe('true');
    expect(await harness.attribute('[data-role-save]', 'aria-describedby')).toBe('role-scope-lost');
    expect(await harness.attribute('[data-role-retire="retire"]', 'aria-disabled')).toBe('true');

    await harness.submit();
    await harness.click('[data-role-retire="retire"]');
    expect(await harness.count('[data-role-retire-confirm]')).toBe(0);
    expect(setup.data.save).not.toHaveBeenCalled();
  });

  it('says why on a narrow screen, where the form is not shown', async () => {
    await loseScope();

    setup.narrow.set(true);
    await fixture.whenStable();

    expect(await harness.count('[data-role-scope-lost]')).toBe(1);
  });

  it('saves to the opened project again after a retry', async () => {
    await loseScope();

    await pressRetry();
    await fixture.whenStable();

    expect(setup.resolveScope).toHaveBeenLastCalledWith('o1', 'p1');
    expect(await harness.count('[data-role-scope-lost]')).toBe(0);
    expect(await harness.attribute('[data-role-save]', 'aria-disabled')).toBeNull();
    await harness.submit();
    expect(setup.data.save).toHaveBeenCalledTimes(1);
    expect(setup.data.save.mock.calls[0]?.[0]).toBe('p1');
  });

  it('sends no write after two failed retries, and saves after the third succeeds', async () => {
    await loseScope();
    setup.resolveScope.mockResolvedValueOnce('unavailable').mockResolvedValueOnce('unavailable');

    for (let attempt = 0; attempt < 2; attempt++) {
      await pressRetry();
      await fixture.whenStable();
      await harness.submit();

      expect(await harness.count('[data-role-scope-lost]')).toBe(1);
      expect(document.activeElement?.matches('[data-role-scope-retry]')).toBe(true);
    }
    expect(setup.data.save).not.toHaveBeenCalled();

    await pressRetry();
    await fixture.whenStable();
    await harness.submit();

    expect(setup.data.save).toHaveBeenCalledTimes(1);
    expect(setup.data.save.mock.calls[0]?.[0]).toBe('p1');
  });

  it('resolves the project once for a second click while the retry is in flight', async () => {
    await loseScope();
    const answer = holdRetry();
    const calls = setup.resolveScope.mock.calls.length;

    await pressRetry();
    await pressRetry();

    expect(setup.resolveScope).toHaveBeenCalledTimes(calls + 1);
    answer('ok');
    await fixture.whenStable();
  });

  it('moves focus from the removed retry button to Save', async () => {
    await loseScope();

    await pressRetry();
    await fixture.whenStable();

    expect(document.activeElement?.matches('[data-role-save]')).toBe(true);
  });

  it('moves focus to the read-only heading on a narrow screen', async () => {
    await loseScope();
    setup.narrow.set(true);
    await fixture.whenStable();

    await pressRetry();
    await fixture.whenStable();

    expect(document.activeElement?.matches('h2[tabindex="-1"]')).toBe(true);
  });

  it('leaves focus where the user moved it while the retry was in flight', async () => {
    await loseScope();
    const answer = holdRetry();

    await pressRetry();
    await harness.fill('role-name', 'Still typing');
    const field = element('#role-name');
    field?.focus();
    answer('ok');
    await fixture.whenStable();

    expect(await harness.count('[data-role-scope-lost]')).toBe(0);
    expect(document.activeElement).toBe(field);
  });

  /** A real click focuses the button first; the harness click does not. */
  async function pressRetry(): Promise<void> {
    element('[data-role-scope-retry]')?.focus();
    await harness.click('[data-role-scope-retry]');
  }

  function element(selector: string): HTMLElement | null {
    return (fixture.nativeElement as HTMLElement).querySelector<HTMLElement>(selector);
  }

  /** The next retry stays unanswered until the returned function is called. */
  function holdRetry(): (answer: 'ok' | 'unavailable') => void {
    let release: (answer: string) => void = () => undefined;
    const pending = new Promise<string>((resolve) => (release = resolve));
    setup.resolveScope.mockImplementationOnce((_org: string, id: string) =>
      pending.then((answer) => {
        if (answer === 'ok') setup.project.set({ id });
        return answer;
      }),
    );
    return release;
  }
});
