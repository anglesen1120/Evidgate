import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import type { SecurityEventRow } from '../../../core/data/security-events-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { SecurityEventsTableComponent } from './security-events-table.component';

class SecurityViewHarness extends ComponentHarness {
  static hostSelector = 'app-security-events-table';
  row(id: string) {
    return this.locatorFor(`[data-view-record="security"][data-record-id="${id}"]`)();
  }
  dialog() {
    return this.documentRootLocatorFactory().locatorForOptional('[role="dialog"]')();
  }
}

function event(id: string, actor: string, message: string): SecurityEventRow {
  return {
    id,
    type: 'support_access',
    severity: 'critical',
    actor: { kind: 'user', id: actor },
    details: { support_grant_id: `grant-${id}`, message },
    created_at: '2026-11-01T00:00:00Z',
  };
}

function stored(): string {
  return Array.from({ length: localStorage.length }, (_, index) => localStorage.key(index))
    .map((key) => `${key}=${localStorage.getItem(key ?? '')}`)
    .join(' ');
}

describe('Security events table View dialog across reloads', () => {
  provideLayoutTestStubs();
  let fixture: ComponentFixture<SecurityEventsTableComponent>;
  let heading: HTMLElement;

  beforeEach(() => {
    heading = document.createElement('h2');
    heading.textContent = 'Security events';
    document.body.append(heading);
    TestBed.configureTestingModule({
      imports: [SecurityEventsTableComponent],
      providers: [provideZonelessChangeDetection()],
    });
    fixture = TestBed.createComponent(SecurityEventsTableComponent);
  });

  afterEach(() => {
    fixture?.destroy();
    heading.remove();
    TestBed.resetTestingModule();
    vi.restoreAllMocks();
  });

  async function render(
    rows: readonly SecurityEventRow[],
    state: { scope?: string | null; settled?: boolean } = {},
  ): Promise<void> {
    fixture.componentRef.setInput('rows', rows);
    fixture.componentRef.setInput('scope', state.scope ?? 'org1');
    fixture.componentRef.setInput('settled', state.settled ?? true);
    fixture.componentRef.setInput('fallbackHeading', heading);
    fixture.detectChanges();
    await fixture.whenStable();
  }

  async function open(id: string): Promise<SecurityViewHarness> {
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, SecurityViewHarness);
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

  it('keeps the selected event by id across refresh and unsettled reloads, then says it is gone', async () => {
    const first = event('event-1', 'actor-first', 'first-detail');
    const second = event('event-2', 'actor-second', 'second-detail');
    await render([first, second]);
    const harness = await open('event-1');
    expect(await (await harness.dialog())?.text()).toContain('event-1');
    const refreshed = { ...first, actor: { kind: 'user', id: 'actor-updated' } };
    await render([second, refreshed]);
    expect(await (await harness.dialog())?.text()).toContain('actor-updated');
    expect(await (await harness.dialog())?.text()).not.toContain('actor-first');
    await render([], { settled: false });
    expect(await (await harness.dialog())?.text()).toContain('actor-updated');
    await render([], { settled: true });
    const gone = await harness.dialog();
    expect(gone).not.toBeNull();
    expect(await gone?.text()).toContain('Record no longer available');
    expect(await gone?.text()).toContain('This record is no longer in the list.');
    expect(await gone?.text()).not.toContain('event-1');
    await render([second, refreshed]);
    expect(await (await harness.dialog())?.text()).toContain('actor-updated');
  });

  it('returns focus to the row View button when the dialog closes after a refresh', async () => {
    const first = event('event-1', 'actor-first', 'first-detail');
    const second = event('event-2', 'actor-second', 'second-detail');
    await render([first]);
    const harness = await open('event-1');
    await render([second, { ...first, actor: { kind: 'user', id: 'actor-updated' } }]);
    expect(await harness.dialog()).not.toBeNull();
    await escape();
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    await vi.waitFor(() =>
      expect(document.activeElement).toBe(
        document.querySelector('[data-view-record="security"][data-record-id="event-1"]'),
      ),
    );
  });

  it('returns focus to the list heading when the event is gone and the dialog closes', async () => {
    await render([event('event-1', 'actor-first', 'first-detail')]);
    await open('event-1');
    await render([event('event-2', 'actor-second', 'second-detail')]);
    await escape();
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    await vi.waitFor(() => expect(document.activeElement).toBe(heading));
  });

  it('never shows an event of another organization after scope changes and does not inject details HTML', async () => {
    const logged = [
      vi.spyOn(console, 'log'),
      vi.spyOn(console, 'warn'),
      vi.spyOn(console, 'error'),
    ];
    const marker = 'other-org@example.test';
    await render([event('event-1', 'first@example.test', '<script>window.__x = 1</script>')], {
      scope: 'org1',
    });
    await open('event-1');
    await render([event('event-1', marker, 'other-org-detail')], { scope: 'org2' });
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, SecurityViewHarness);
    const dialog = await harness.dialog();
    const dialogText = await dialog?.text();
    expect(dialogText).toContain('Record no longer available');
    expect(dialogText).not.toContain('first@example.test');
    expect(dialogText).not.toContain(marker);
    expect(dialogText).not.toContain('other-org-detail');
    expect(stored()).not.toContain(marker);
    expect(logged.map((spy) => JSON.stringify(spy.mock.calls)).join(' ')).not.toContain(marker);
    await escape();
    await vi.waitFor(() => expect(document.activeElement).toBe(heading));
  });
});
