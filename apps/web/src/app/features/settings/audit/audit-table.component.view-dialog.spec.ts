import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import type { AuditEntryDto } from '@evidgate/sdk';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { AuditTableComponent } from './audit-table.component';

class AuditViewHarness extends ComponentHarness {
  static hostSelector = 'app-audit-table';
  row(id: string) {
    return this.locatorFor(`[data-view-record="audit"][data-record-id="${id}"]`)();
  }
  dialog() {
    return this.documentRootLocatorFactory().locatorForOptional('[role="dialog"]')();
  }
}

function row(id: string, requestId: string, actor: string): AuditEntryDto {
  return {
    id,
    seq: 1,
    actor_type: 'user',
    actor_id: actor,
    action: 'project.updated',
    object_type: null,
    object_id: null,
    request_id: requestId,
    prev_hash: 'previous',
    entry_hash: 'entry',
    created_at: '2026-10-25T00:00:00Z',
  };
}

function stored(): string {
  return Array.from({ length: localStorage.length }, (_, index) => localStorage.key(index))
    .map((key) => `${key}=${localStorage.getItem(key ?? '')}`)
    .join(' ');
}

describe('Audit table View dialog across reloads', () => {
  provideLayoutTestStubs();
  let fixture: ComponentFixture<AuditTableComponent>;
  let heading: HTMLElement;

  beforeEach(() => {
    heading = document.createElement('h2');
    heading.textContent = 'Audit activity';
    document.body.append(heading);
    TestBed.configureTestingModule({
      imports: [AuditTableComponent],
      providers: [provideZonelessChangeDetection()],
    });
    fixture = TestBed.createComponent(AuditTableComponent);
  });

  afterEach(() => {
    fixture?.destroy();
    heading.remove();
    TestBed.resetTestingModule();
    vi.restoreAllMocks();
  });

  async function render(
    rows: readonly AuditEntryDto[],
    state: { scope?: string | null; settled?: boolean } = {},
  ): Promise<void> {
    fixture.componentRef.setInput('rows', rows);
    fixture.componentRef.setInput('scope', state.scope ?? 'org1');
    fixture.componentRef.setInput('settled', state.settled ?? true);
    fixture.componentRef.setInput('fallbackHeading', heading);
    fixture.detectChanges();
    await fixture.whenStable();
  }

  async function open(id: string): Promise<AuditViewHarness> {
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, AuditViewHarness);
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

  it('keeps the selected entry by id across refresh and unsettled reloads, then says it is gone', async () => {
    const first = row('audit-1', 'req-first', 'first@example.test');
    const second = row('audit-2', 'req-second', 'other@example.test');
    await render([first, second]);
    const harness = await open('audit-1');
    expect(await (await harness.dialog())?.text()).toContain('req-first');
    const refreshed = { ...first, request_id: 'req-updated' };
    await render([second, refreshed]);
    expect(await (await harness.dialog())?.text()).toContain('req-updated');
    expect(await (await harness.dialog())?.text()).not.toContain('req-first');
    await render([], { settled: false });
    expect(await (await harness.dialog())?.text()).toContain('req-updated');
    await render([], { settled: true });
    const gone = await harness.dialog();
    expect(gone).not.toBeNull();
    expect(await gone?.text()).toContain('Record no longer available');
    expect(await gone?.text()).toContain('This record is no longer in the list.');
    expect(await gone?.text()).not.toContain('req-updated');
    expect(await gone?.text()).not.toContain('first@example.test');
    await render([second, refreshed]);
    expect(await (await harness.dialog())?.text()).toContain('req-updated');
  });

  it('returns focus to the row View button when the dialog closes after a refresh', async () => {
    const first = row('audit-1', 'req-first', 'first@example.test');
    const second = row('audit-2', 'req-second', 'other@example.test');
    await render([first]);
    const harness = await open('audit-1');
    await render([second, { ...first, request_id: 'req-updated' }]);
    expect(await harness.dialog()).not.toBeNull();
    await escape();
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    await vi.waitFor(() =>
      expect(document.activeElement).toBe(
        document.querySelector('[data-view-record="audit"][data-record-id="audit-1"]'),
      ),
    );
  });

  it('returns focus to the list heading when the entry is gone and the dialog closes', async () => {
    await render([row('audit-1', 'req-first', 'first@example.test')]);
    await open('audit-1');
    await render([row('audit-2', 'req-second', 'other@example.test')]);
    await escape();
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    await vi.waitFor(() => expect(document.activeElement).toBe(heading));
  });

  it('never shows an entry of another organization after scope changes', async () => {
    const logged = [
      vi.spyOn(console, 'log'),
      vi.spyOn(console, 'warn'),
      vi.spyOn(console, 'error'),
    ];
    await render([row('audit-1', 'req-first', 'first@example.test')], { scope: 'org1' });
    await open('audit-1');
    await render([row('audit-1', 'req-other-org', 'other@example.test')], { scope: 'org2' });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, AuditViewHarness);
    const dialogText = await (await harness.dialog())?.text();
    expect(dialogText).toContain('Record no longer available');
    expect(dialogText).not.toContain('req-first');
    expect(dialogText).not.toContain('req-other-org');
    expect(dialogText).not.toContain('other@example.test');
    expect(stored()).not.toContain('other@example.test');
    expect(logged.map((spy) => JSON.stringify(spy.mock.calls)).join(' ')).not.toContain(
      'other@example.test',
    );
    await escape();
    await vi.waitFor(() => expect(document.activeElement).toBe(heading));
  });
});
