import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import type { MembershipView } from '@evidgate/sdk';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { MemberListComponent } from './member-list.component';
import { MEMBERS_DESKTOP } from './members-page.test-fixtures';

class MemberViewHarness extends ComponentHarness {
  static hostSelector = 'app-member-list';
  row(id: string) {
    return this.locatorFor(`[data-view-record="member"][data-record-id="${id}"]`)();
  }
  readonly edit = this.documentRootLocatorFactory().locatorFor('[data-member-dialog-edit]');
  dialog() {
    return this.documentRootLocatorFactory().locatorForOptional('[role="dialog"]')();
  }
}

function member(id: string, email: string): MembershipView {
  return {
    id,
    org_id: 'org1',
    invited_email: email,
    status: 'active',
    roles: [],
    created_at: '2026-10-25T00:00:00Z',
    updated_at: '2026-10-25T00:00:00Z',
    version: 1,
  };
}

function stored(): string {
  return Array.from({ length: localStorage.length }, (_, index) => localStorage.key(index))
    .map((key) => `${key}=${localStorage.getItem(key ?? '')}`)
    .join(' ');
}

describe('Member list View dialog across reloads', () => {
  provideLayoutTestStubs();
  let fixture: ComponentFixture<MemberListComponent>;
  let heading: HTMLElement;

  beforeEach(() => {
    heading = document.createElement('h2');
    heading.textContent = 'Members';
    document.body.append(heading);
    TestBed.configureTestingModule({
      imports: [MemberListComponent],
      providers: [provideZonelessChangeDetection(), MEMBERS_DESKTOP],
    });
    fixture = TestBed.createComponent(MemberListComponent);
  });

  afterEach(() => {
    fixture?.destroy();
    heading.remove();
    TestBed.resetTestingModule();
    vi.restoreAllMocks();
  });

  async function render(
    rows: readonly MembershipView[],
    state: { scope?: string | null; settled?: boolean } = {},
  ): Promise<void> {
    fixture.componentRef.setInput('members', rows);
    fixture.componentRef.setInput('canWrite', false);
    fixture.componentRef.setInput('scope', state.scope ?? 'org1');
    fixture.componentRef.setInput('settled', state.settled ?? true);
    fixture.componentRef.setInput('fallbackHeading', heading);
    fixture.detectChanges();
    await fixture.whenStable();
  }

  async function open(id: string): Promise<MemberViewHarness> {
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, MemberViewHarness);
    const button = await harness.row(id);
    await button.focus();
    await button.click();
    fixture.detectChanges();
    await fixture.whenStable();
    await vi.waitFor(async () => expect(await harness.dialog()).not.toBeNull());
    return harness;
  }

  it('still edits roles from the view when a filter has hidden the row, from the heading', async () => {
    const first = member('m-1', 'first@example.test');
    await render([first]);
    fixture.componentRef.setInput('canWrite', true);
    const edited = vi.fn();
    fixture.componentInstance.editRoles.subscribe(edited);
    const harness = await open('m-1');
    fixture.componentRef.setInput('shown', []);
    await fixture.whenStable();
    await (await harness.edit()).click();
    expect(edited).toHaveBeenCalledExactlyOnceWith({ member: first, opener: heading });
    expect(await harness.dialog()).toBeNull();
  });

  async function escape(): Promise<void> {
    document
      .querySelector('[role="dialog"]')
      ?.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', keyCode: 27, bubbles: true }));
    fixture.detectChanges();
    await fixture.whenStable();
  }

  it('keeps the selected member by id across refresh and unsettled reloads, then says it is gone', async () => {
    const first = member('m-1', 'first@example.test');
    const second = member('m-2', 'other@example.test');
    await render([first, second]);
    const harness = await open('m-1');
    expect(await (await harness.dialog())?.text()).toContain('first@example.test');
    const refreshed = { ...first, invited_email: 'updated@example.test' };
    await render([second, refreshed]);
    expect(await (await harness.dialog())?.text()).toContain('updated@example.test');
    expect(await (await harness.dialog())?.text()).not.toContain('first@example.test');
    await render([], { settled: false });
    expect(await (await harness.dialog())?.text()).toContain('updated@example.test');
    await render([], { settled: true });
    const gone = await harness.dialog();
    expect(gone).not.toBeNull();
    expect(await gone?.text()).toContain('Record no longer available');
    expect(await gone?.text()).toContain('This record is no longer in the list.');
    expect(await gone?.text()).not.toContain('updated@example.test');
    await render([second, refreshed]);
    expect(await (await harness.dialog())?.text()).toContain('updated@example.test');
  });

  it('returns focus to the row View button when the dialog closes after a refresh', async () => {
    const first = member('m-1', 'first@example.test');
    const second = member('m-2', 'other@example.test');
    await render([first]);
    const harness = await open('m-1');
    await render([second, { ...first, invited_email: 'updated@example.test' }]);
    expect(await harness.dialog()).not.toBeNull();
    await escape();
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    await vi.waitFor(() =>
      expect(document.activeElement).toBe(
        document.querySelector('[data-view-record="member"][data-record-id="m-1"]'),
      ),
    );
  });

  it('returns focus to the list heading when the member is gone and the dialog closes', async () => {
    await render([member('m-1', 'first@example.test')]);
    await open('m-1');
    await render([member('m-2', 'other@example.test')]);
    await escape();
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    await vi.waitFor(() => expect(document.activeElement).toBe(heading));
  });

  it('never shows a member of another organization after scope changes', async () => {
    const logged = [
      vi.spyOn(console, 'log'),
      vi.spyOn(console, 'warn'),
      vi.spyOn(console, 'error'),
    ];
    await render([member('m-1', 'first@example.test')], { scope: 'org1' });
    await open('m-1');
    await render([member('m-1', 'other-org@example.test')], { scope: 'org2' });
    const dialogText = await (
      await (await TestbedHarnessEnvironment.harnessForFixture(fixture, MemberViewHarness)).dialog()
    )?.text();
    expect(dialogText).toContain('Record no longer available');
    expect(dialogText).not.toContain('first@example.test');
    expect(dialogText).not.toContain('other-org@example.test');
    expect(stored()).not.toContain('other-org@example.test');
    expect(logged.map((spy) => JSON.stringify(spy.mock.calls)).join(' ')).not.toContain(
      'other-org@example.test',
    );
    await escape();
    await vi.waitFor(() => expect(document.activeElement).toBe(heading));
  });
});
