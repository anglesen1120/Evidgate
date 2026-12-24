import { InteractivityChecker } from '@angular/cdk/a11y';
import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { SessionStore } from '../../../core/session/session.store';
import { EditRolesDialogComponent } from './edit-roles-dialog.component';
import {
  FakeEditRolesStore,
  admin,
  lastAdmin,
  membership,
  viewer,
} from './edit-roles-dialog.test-fixtures';
import { MembersStore } from './members.store';
import { MEMBERS_DESKTOP } from './members-page.test-fixtures';

class DialogHarness extends ComponentHarness {
  static hostSelector = '[data-members-dialog="edit-roles"]';
  readonly save = this.locatorFor('[data-members-submit]');
  readonly secondary = this.locatorFor('[data-members-secondary]');
  readonly discard = this.locatorForOptional('[data-members-discard]');
  readonly unchanged = this.locatorForOptional('#members-edit-unchanged');
  readonly confirmNote = this.locatorForOptional('#members-edit-confirm');
  readonly removes = this.locatorForOptional('[data-members-role-removes]');
  readonly requestId = this.locatorForOptional('[data-request-id]');
  readonly option = (id: string) =>
    this.locatorFor(`[data-role-id="${id}"] button[role="checkbox"]`)();
}

describe('EditRolesDialogComponent confirmation and discard', () => {
  let fixture: ComponentFixture<EditRolesDialogComponent>;
  let store: FakeEditRolesStore;
  let opener: HTMLButtonElement;

  beforeEach(() => {
    store = new FakeEditRolesStore();
    TestBed.configureTestingModule({
      imports: [EditRolesDialogComponent],
      providers: [
        provideZonelessChangeDetection(),
        MEMBERS_DESKTOP,
        { provide: MembersStore, useValue: store },
        { provide: SessionStore, useValue: { has: () => true } },
      ],
    });
    vi.spyOn(TestBed.inject(InteractivityChecker), 'isVisible').mockReturnValue(true);
    fixture = TestBed.createComponent(EditRolesDialogComponent);
    opener = document.createElement('button');
    document.body.append(opener);
  });
  afterEach(() => {
    TestBed.resetTestingModule();
    opener.remove();
    vi.restoreAllMocks();
  });

  async function open(): Promise<DialogHarness> {
    fixture.componentInstance.open(membership, opener);
    await fixture.whenStable();
    return TestbedHarnessEnvironment.documentRootLoader(fixture).getHarness(DialogHarness);
  }
  it('asks before removing a role and sends nothing until the removal is confirmed', async () => {
    const dialog = await open();
    await (await dialog.option(admin.id)).click();
    await (await dialog.save()).click();
    expect(await dialog.confirmNote()).not.toBeNull();
    expect(await (await dialog.removes())?.text()).toContain('Tenant admin');
    expect(store.changeRoles).not.toHaveBeenCalled();

    await (await dialog.secondary()).click();
    expect(await dialog.confirmNote()).toBeNull();
    expect(await (await dialog.option(admin.id)).getAttribute('aria-checked')).toBe('false');

    await (await dialog.save()).click();
    await (await dialog.save()).click();
    expect(store.changeRoles).toHaveBeenCalledTimes(1);
    expect(store.changeRoles.mock.calls[0]![1].map(({ kind }) => kind)).toEqual(['revoke']);
  });

  it('ignores the trailing click of a double click on the confirmation', async () => {
    const dialog = await open();
    await (await dialog.option(admin.id)).click();
    await (await dialog.save()).click();
    const save = document.querySelector<HTMLButtonElement>('[data-members-submit]')!;
    save.dispatchEvent(new MouseEvent('click', { bubbles: true, detail: 2 }));
    await fixture.whenStable();
    expect(store.changeRoles).not.toHaveBeenCalled();
  });

  it('does not let a double-clicked Retry answer the removal confirmation', async () => {
    store.changeRoles.mockImplementation(() => {
      const error = { ...lastAdmin, kind: 'rate_limited' as const, retryable: true };
      store.editState.set({ phase: 'failed', error });
      return Promise.resolve(false);
    });
    const dialog = await open();
    await (await dialog.option(admin.id)).click();
    await (await dialog.save()).click();
    await (await dialog.save()).click();
    store.changeRoles.mockClear();

    const retry = document.querySelector<HTMLButtonElement>(
      '[data-members-dialog="edit-roles"] app-retry-after button',
    )!;
    // Both clicks land before the view updates.
    retry.click();
    retry.click();
    await fixture.whenStable();

    expect(store.changeRoles).not.toHaveBeenCalled();
    expect(await dialog.confirmNote()).not.toBeNull();
    expect(document.querySelector('app-retry-after')).toBeNull();
  });

  it('sends a grant-only change without a confirmation step', async () => {
    const dialog = await open();
    await (await dialog.option(viewer.id)).click();
    await (await dialog.save()).click();
    expect(store.changeRoles).toHaveBeenCalledTimes(1);
  });

  it('explains the disabled Save of an unchanged draft and drops the reason once it differs', async () => {
    const dialog = await open();
    expect(await (await dialog.save()).getAttribute('aria-describedby')).toContain(
      'members-edit-unchanged',
    );
    expect(await (await dialog.unchanged())?.text()).toBe('No changes to save yet.');
    await (await dialog.option(viewer.id)).click();
    expect(await dialog.unchanged()).toBeNull();
  });

  it('keeps an unsaved draft until Discard is chosen', async () => {
    const dialog = await open();
    await (await dialog.option(viewer.id)).click();
    await (await dialog.secondary()).click();
    expect(await dialog.discard()).not.toBeNull();
    const content = document.querySelector('[data-members-dialog="edit-roles"]');
    expect(content?.getAttribute('data-state')).toBe('open');

    await (await dialog.secondary()).click();
    expect(await dialog.discard()).toBeNull();
    expect(await (await dialog.option(viewer.id)).getAttribute('aria-checked')).toBe('true');

    await (await dialog.secondary()).click();
    await (await dialog.discard())!.click();
    expect(content?.getAttribute('data-state')).not.toBe('open');
    expect(store.changeRoles).not.toHaveBeenCalled();
  });

  it.each([
    ['conflict', 'Request ID: request1'],
    ['rate_limited', null],
  ] as const)('shows the request id once for a %s refusal', async (kind, expected) => {
    store.changeRoles.mockImplementation(() => {
      store.editState.set({ phase: 'failed', error: { ...lastAdmin, kind, retryable: false } });
      return Promise.resolve(false);
    });
    const dialog = await open();
    await (await dialog.option(viewer.id)).click();
    await (await dialog.save()).click();
    const shown = await dialog.requestId();
    expect(shown ? await shown.text() : null).toBe(expected);
  });
});
