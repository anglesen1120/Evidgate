import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import type { IngestTokenView } from '@evidgate/sdk';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { ROTATION_CLOCK } from './rotation-reminder-chip.component';
import { SecretReferenceListComponent } from './secret-reference-list.component';
import { SECRET_DESKTOP_PROVIDER, base } from './secrets-page.testing';

const SECRET_MARKER = 'eg_secret_value_must_not_render';

class SecretViewHarness extends ComponentHarness {
  static hostSelector = 'app-secret-reference-list';
  row(id: string) {
    return this.locatorFor(`[data-view-record="secret"][data-record-id="${id}"]`)();
  }
  dialog() {
    return this.documentRootLocatorFactory().locatorForOptional('[role="dialog"]')();
  }
}

function reference(id: string, name: string): IngestTokenView {
  const row: IngestTokenView = { ...base, id, name, prefix: id };
  Object.assign(row, { token_value: SECRET_MARKER });
  return row;
}

function stored(): string {
  return Array.from({ length: localStorage.length }, (_, index) => localStorage.key(index))
    .map((key) => `${key}=${localStorage.getItem(key ?? '')}`)
    .join(' ');
}

describe('Secret reference list View dialog across reloads', () => {
  provideLayoutTestStubs();
  let fixture: ComponentFixture<SecretReferenceListComponent>;
  let heading: HTMLElement;

  beforeEach(() => {
    heading = document.createElement('h2');
    heading.textContent = 'Secrets';
    document.body.append(heading);
    TestBed.configureTestingModule({
      imports: [SecretReferenceListComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: ROTATION_CLOCK, useValue: () => new Date('2026-11-01T00:00:00Z') },
        SECRET_DESKTOP_PROVIDER,
      ],
    });
    fixture = TestBed.createComponent(SecretReferenceListComponent);
  });

  afterEach(() => {
    fixture?.destroy();
    heading.remove();
    TestBed.resetTestingModule();
    vi.restoreAllMocks();
  });

  async function render(
    rows: readonly IngestTokenView[],
    state: { scope?: string | null; settled?: boolean } = {},
  ): Promise<void> {
    fixture.componentRef.setInput('rows', rows);
    fixture.componentRef.setInput('canWrite', false);
    fixture.componentRef.setInput('scope', state.scope ?? 'project-1');
    fixture.componentRef.setInput('settled', state.settled ?? true);
    fixture.componentRef.setInput('fallbackHeading', heading);
    fixture.detectChanges();
    await fixture.whenStable();
  }

  async function open(id: string): Promise<SecretViewHarness> {
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, SecretViewHarness);
    const button = await harness.row(id);
    await button.focus();
    await button.click();
    fixture.detectChanges();
    await fixture.whenStable();
    await vi.waitFor(async () => expect(await harness.dialog()).not.toBeNull());
    return harness;
  }

  async function escape(): Promise<void> {
    document
      .querySelector('[role="dialog"]')
      ?.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', keyCode: 27, bubbles: true }));
    fixture.detectChanges();
    await fixture.whenStable();
  }

  it('keeps the selected reference by id across refresh and unsettled reloads, then says it is gone', async () => {
    const first = reference('s-1', 'First reference');
    const second = reference('s-2', 'Other reference');
    await render([first, second]);
    const harness = await open('s-1');
    expect(await (await harness.dialog())?.text()).toContain('First reference');
    const refreshed = { ...first, name: 'Updated reference' };
    await render([second, refreshed]);
    expect(await (await harness.dialog())?.text()).toContain('Updated reference');
    expect(await (await harness.dialog())?.text()).not.toContain('First reference');
    await render([], { settled: false });
    expect(await (await harness.dialog())?.text()).toContain('Updated reference');
    await render([], { settled: true });
    const gone = await harness.dialog();
    expect(gone).not.toBeNull();
    expect(await gone?.text()).toContain('Record no longer available');
    expect(await gone?.text()).toContain('This record is no longer in the list.');
    expect(await gone?.text()).not.toContain('Updated reference');
    await render([second, refreshed]);
    expect(await (await harness.dialog())?.text()).toContain('Updated reference');
  });

  it('returns focus to the row View button when the dialog closes after a refresh', async () => {
    const first = reference('s-1', 'First reference');
    const second = reference('s-2', 'Other reference');
    await render([first]);
    const harness = await open('s-1');
    await render([second, { ...first, name: 'Updated reference' }]);
    expect(await harness.dialog()).not.toBeNull();
    await escape();
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    await vi.waitFor(() =>
      expect(document.activeElement).toBe(
        document.querySelector('[data-view-record="secret"][data-record-id="s-1"]'),
      ),
    );
  });

  it('returns focus to the list heading when the reference is gone and the dialog closes', async () => {
    await render([reference('s-1', 'First reference')]);
    await open('s-1');
    await render([reference('s-2', 'Other reference')]);
    await escape();
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    await vi.waitFor(() => expect(document.activeElement).toBe(heading));
  });

  it('never shows a reference of another project after scope changes and leaks no secret', async () => {
    const logged = [
      vi.spyOn(console, 'log'),
      vi.spyOn(console, 'warn'),
      vi.spyOn(console, 'error'),
    ];
    await render([reference('s-1', 'First reference')], { scope: 'project-1' });
    await open('s-1');
    await render([reference('s-1', 'Other project reference')], { scope: 'project-2' });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, SecretViewHarness);
    const dialogText = await (await harness.dialog())?.text();
    expect(dialogText).toContain('Record no longer available');
    expect(dialogText).not.toContain('First reference');
    expect(dialogText).not.toContain('Other project reference');
    expect(document.body.textContent).not.toContain(SECRET_MARKER);
    expect(stored()).not.toContain(SECRET_MARKER);
    expect(logged.map((spy) => JSON.stringify(spy.mock.calls)).join(' ')).not.toContain(
      SECRET_MARKER,
    );
    await escape();
    await vi.waitFor(() => expect(document.activeElement).toBe(heading));
  });
});
