import { InteractivityChecker } from '@angular/cdk/a11y';
import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute } from '@angular/router';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { FakeMembersStore, MEMBERS_DESKTOP, lastAdmin } from './members-page.test-fixtures';
import { MembersPage } from './members.page';
import { MembersStore } from './members.store';

class DirectoryHarness extends ComponentHarness {
  static hostSelector = 'app-members-page';
  readonly rows = this.locatorForAll('[data-members-row]');
  readonly search = this.locatorFor('#member-search');
  readonly chip = (key: string) => this.locatorFor(`[data-filter-chip="${key}"]`)();
  readonly scope = this.locatorFor('[data-members-filter-scope]');
  readonly noMatches = this.locatorForOptional('[data-members-no-matches]');
  readonly clear = this.locatorFor('[data-members-no-matches] button');
  readonly view = (id: string) =>
    this.locatorFor(`[data-view-record="member"][data-record-id="${id}"]`)();
  readonly invite = this.locatorFor('[data-members-invite-open]');
  readonly inviteReason = this.locatorForOptional('#members-invite-blocked');
  readonly compare = this.locatorFor('[data-members-compare]');
  readonly editFromView = this.documentRootLocatorFactory().locatorForOptional(
    '[data-member-dialog-edit]',
  );
  readonly removeFromView = this.documentRootLocatorFactory().locatorForOptional(
    '[data-member-dialog-remove]',
  );
  readonly editDialog = this.documentRootLocatorFactory().locatorForOptional(
    '[data-members-dialog="edit-roles"]',
  );
  readonly viewDialog = this.documentRootLocatorFactory().locatorForOptional(
    '[data-member-permissions]',
  );
  readonly removeFacts = this.documentRootLocatorFactory().locatorForOptional(
    '[data-members-remove-facts]',
  );
}

describe('Members directory on the settings page', () => {
  provideLayoutTestStubs();
  let store: FakeMembersStore;
  const granted = signal(true);

  beforeEach(() => {
    granted.set(true);
    store = new FakeMembersStore();
    TestBed.configureTestingModule({
      imports: [MembersPage],
      providers: [
        provideZonelessChangeDetection(),
        MEMBERS_DESKTOP,
        { provide: ActivatedRoute, useValue: { snapshot: { data: {} } } },
        {
          provide: SessionStore,
          useValue: {
            currentOrg: signal({ id: 'org1', name: 'Acme' }),
            has: (code: string) => code === 'membership:write' && granted(),
          },
        },
      ],
    });
    TestBed.overrideComponent(MembersPage, {
      set: { providers: [{ provide: MembersStore, useValue: store }] },
    });
  });
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.restoreAllMocks();
  });

  async function render(): Promise<DirectoryHarness> {
    vi.spyOn(TestBed.inject(InteractivityChecker), 'isVisible').mockReturnValue(true);
    const fixture = TestBed.createComponent(MembersPage);
    fixture.detectChanges();
    return TestbedHarnessEnvironment.harnessForFixture(fixture, DirectoryHarness);
  }

  it('narrows only the loaded rows and says other pages exist when they do', async () => {
    store.hasMore.set(true);
    const harness = await render();
    expect(await (await harness.scope()).text()).toContain('Other pages have more members');

    await (await harness.chip('pending')).click();
    expect(await harness.rows()).toHaveLength(1);
    await (await harness.search()).setInputValue('nobody');
    await (await harness.search()).dispatchEvent('input');
    expect(await (await harness.noMatches())?.text()).toContain('Other pages may hold a match.');

    await (await harness.clear()).click();
    expect(await harness.noMatches()).toBeNull();
    expect(await harness.rows()).toHaveLength(3);
  });

  it('does not mention other pages when every member is loaded', async () => {
    const harness = await render();
    expect(await (await harness.scope()).text()).not.toContain('Other pages');
    await (await harness.search()).setInputValue('nobody');
    await (await harness.search()).dispatchEvent('input');
    expect(await (await harness.noMatches())?.text()).not.toContain('Other pages');
  });

  it('hands the viewed member to role editing and closes the view', async () => {
    const harness = await render();
    await (await harness.view('owner')).click();
    expect(await (await harness.viewDialog())?.text()).toContain('membership:read');
    await (await harness.editFromView())!.click();
    expect(await harness.viewDialog()).toBeNull();
    expect(await harness.editDialog()).not.toBeNull();
  });

  it('offers no write action in the view without membership:write', async () => {
    granted.set(false);
    const harness = await render();
    await (await harness.view('owner')).click();
    expect(await harness.viewDialog()).not.toBeNull();
    expect(await harness.editFromView()).toBeNull();
    expect(await harness.removeFromView()).toBeNull();
  });

  it('shows the roles that removal takes away', async () => {
    const harness = await render();
    await (await harness.view('owner')).click();
    await (await harness.removeFromView())!.click();
    expect(await (await harness.removeFacts())?.text()).toContain('Tenant admin');
  });

  it.each([
    [403, true],
    [500, false],
  ] as const)('blocks Invite after a %s directory refusal: %s', async (status, blocked) => {
    store.phase.set('error');
    store.loadError.set({ ...lastAdmin, status, kind: blocked ? 'forbidden' : 'unexpected' });
    const harness = await render();
    expect(await (await harness.invite()).getProperty('disabled')).toBe(blocked);
    expect((await harness.inviteReason()) !== null).toBe(blocked);
  });

  it('moves focus to the full role matrix from Compare roles', async () => {
    const harness = await render();
    await (await harness.compare()).click();
    expect(document.activeElement?.id).toBe('members-full-matrix');
  });
});
