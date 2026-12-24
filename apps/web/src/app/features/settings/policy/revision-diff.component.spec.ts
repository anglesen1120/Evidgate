import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { signal } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import type { PolicyRevisionDto, PolicyRevisionSummaryDto } from '@evidgate/sdk';
import { ApiRequestError, type ApiError } from '../../../core/http/api-error';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { MAX_DIFF_VALUE_CHARS } from './policy-diff';
import { rootElement } from './policy-reads.test-support';
import { PolicyStore } from './policy.store';
import { RevisionDiffComponent } from './revision-diff.component';

provideLayoutTestStubs();

const previous: PolicyRevisionDto = {
  id: 'a',
  project_id: 'project',
  revision_no: 1,
  hash: 'hash-1',
  state: 'retired',
  created_by: 'actor',
  created_at: '2026-10-26T00:00:00Z',
  version: 1,
  body: { required_cases: ['old'], flaky_budget: 1 },
};
const head: PolicyRevisionDto = {
  ...previous,
  id: 'b',
  revision_no: 2,
  state: 'active',
  body: { flaky_budget: 2, critical_cases: ['<img src=x onerror=1>'] },
};
const failure: ApiError = {
  kind: 'network',
  status: 0,
  code: 'network_error',
  message: 'Network <b>unavailable</b>',
  requestId: null,
  details: [],
  retryable: true,
  retryAfterSeconds: null,
};
class FakePolicyStore {
  readonly projectId = signal<string | null>('project');
  readonly openedRevision = signal<PolicyRevisionSummaryDto | null>(null);
  readonly revisions = signal<readonly PolicyRevisionSummaryDto[]>([previous, head]);
  readonly headRevisionId = signal<string | null>('b');
  readonly loadBody = vi.fn<(id: string) => Promise<PolicyRevisionDto>>((id) =>
    Promise.resolve(id === 'a' ? previous : head),
  );
}
class DiffSelectionHarness extends ComponentHarness {
  static hostSelector = 'app-revision-diff';
  readonly base = this.locatorFor('#policy-diff-base');
  readonly target = this.locatorFor('#policy-diff-target');
  readonly changes = this.locatorForAll('[data-diff-path]');
}
// Applies to every test in this file. Idle wall of the slowest is 330 ms; the smoke run hit the
// 5000 ms default here after the fuzz stage (CPU contention), so 15 s keeps a ~1.3x margin only (11.3 s of 15 s under smoke load).
describe('RevisionDiffComponent', { timeout: 15_000 }, () => {
  let store: FakePolicyStore;
  beforeEach(() => {
    store = new FakePolicyStore();
    TestBed.configureTestingModule({ providers: [{ provide: PolicyStore, useValue: store }] });
  });
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.restoreAllMocks();
  });
  /**
   * Flush what the component awaits and re-render. The house `await whenStable(); detectChanges()`
   * is not enough here: the body reads are plain promises the harness does not track, so the state
   * a read resolves (or rejects) to only reaches the DOM after the microtask queue is drained.
   */
  async function settle(fixture: ComponentFixture<RevisionDiffComponent>): Promise<void> {
    await fixture.whenStable();
    for (let round = 0; round < 2; round += 1) {
      // `new Promise` rather than `Promise.withResolvers`: the app compiles with `lib: ES2022`.
      await new Promise<void>((resolve) => {
        setTimeout(resolve, 0);
      });
      fixture.detectChanges();
    }
  }
  async function render() {
    const fixture = TestBed.createComponent(RevisionDiffComponent);
    fixture.detectChanges();
    await settle(fixture);
    return { fixture, root: rootElement(fixture) };
  }
  async function choose(
    fixture: ComponentFixture<RevisionDiffComponent>,
    root: HTMLElement,
    selector: string,
    label: string,
  ): Promise<void> {
    const trigger = root.querySelector<HTMLButtonElement>(selector);
    if (!trigger) throw new Error('Expected revision picker');
    trigger.click();
    await fixture.whenStable();
    const option = [...document.querySelectorAll<HTMLElement>('[role="option"]')].find(
      (item) => item.textContent?.trim() === label,
    );
    if (!option) throw new Error(`Expected option ${label}`);
    option.click();
    await settle(fixture);
  }
  it('can compare the opened revision even when it is outside the current history page', async () => {
    store.revisions.set([previous]);
    store.openedRevision.set(head);
    const { fixture } = await render();
    fixture.componentRef.setInput('selectedRevisionId', head.id);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(
      fixture,
      DiffSelectionHarness,
    );
    expect(await (await harness.target()).text()).toContain('Revision 2');
    expect(await (await harness.base()).text()).toContain('Revision 1');
    expect(await harness.changes()).not.toHaveLength(0);
  });
  it('retains selected base, target and comparison when history moves off their page', async () => {
    const { fixture } = await render();
    fixture.componentRef.setInput('selectedRevisionId', head.id);
    const harness = await TestbedHarnessEnvironment.harnessForFixture(
      fixture,
      DiffSelectionHarness,
    );
    const before = await Promise.all((await harness.changes()).map((row) => row.text()));
    store.loadBody.mockClear();
    store.revisions.set([{ ...head, id: 'later', revision_no: 3 }]);
    await settle(fixture);
    expect(await (await harness.base()).text()).toContain('Revision 1');
    expect(await (await harness.target()).text()).toContain('Revision 2');
    expect(await Promise.all((await harness.changes()).map((row) => row.text()))).toEqual(before);
    expect(store.loadBody).not.toHaveBeenCalled();
    store.revisions.set([previous, head]);
    await settle(fixture);
    expect(await (await harness.target()).text()).toContain('Revision 2');
  });
  it('labels its keyboard picker and dismisses it with Escape without changing the comparison', async () => {
    const { fixture, root } = await render();
    const trigger = root.querySelector<HTMLButtonElement>('#policy-diff-target');
    if (!trigger) throw new Error('Expected target picker');
    expect(root.querySelector('label[for="policy-diff-target"]')?.textContent).toContain(
      'Target revision',
    );
    trigger.focus();
    trigger.dispatchEvent(
      new KeyboardEvent('keydown', { key: 'ArrowDown', keyCode: 40, bubbles: true }),
    );
    await fixture.whenStable();
    expect(trigger.getAttribute('aria-expanded')).toBe('true');
    document.activeElement?.dispatchEvent(
      new KeyboardEvent('keydown', { key: 'Escape', keyCode: 27, bubbles: true }),
    );
    await fixture.whenStable();
    expect(trigger.getAttribute('aria-expanded')).toBe('false');
    expect(trigger.textContent).toContain('Revision 2');
    expect(document.activeElement).toBe(trigger);
  });
  it('defaults to head versus the previous revision and renders all difference kinds as text', async () => {
    const { root } = await render();
    expect(root.querySelector('#policy-diff-base')?.textContent).toContain('Revision 1');
    expect(root.querySelector('#policy-diff-target')?.textContent).toContain('Revision 2');
    expect(store.loadBody).toHaveBeenCalledWith('a');
    expect(store.loadBody).toHaveBeenCalledWith('b');
    expect(root.querySelector('[data-diff-kind="added"]')?.textContent).toContain(
      '<img src=x onerror=1>',
    );
    expect(root.querySelector('[data-diff-kind="removed"]')?.getAttribute('data-diff-path')).toBe(
      '/required_cases',
    );
    expect(root.querySelector('[data-diff-kind="changed"]')?.getAttribute('data-diff-path')).toBe(
      '/flaky_budget',
    );
    expect(root.querySelector('img')).toBeNull();
    expect(root.querySelector('[onerror]')).toBeNull();
  });
  it('renders every row of a set change at one array pointer, including clipped twins', async () => {
    // A primitive-set change reports one row per element and all of them at the ARRAY's pointer,
    // and a long value is rendered clipped, so two elements can read as the same text. The rows
    // still have to render one each, which is why the list is tracked by the row itself.
    const shared = 'x'.repeat(210);
    store.loadBody.mockImplementation((id) =>
      Promise.resolve({
        ...previous,
        body:
          id === 'a'
            ? { required_cases: ['case-a', 'case-b'] }
            : { required_cases: ['case-a', `${shared}-1`, `${shared}-2`] },
      }),
    );

    // Angular reports a duplicate track key as a console warning (NG0955), not as a throw, so the
    // assertion has to look at the warning: a path- or value-derived key trips it for this fixture.
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);

    const { fixture, root } = await render();
    await choose(fixture, root, '#policy-diff-target', 'Revision 1');
    await choose(fixture, root, '#policy-diff-target', 'Revision 2');
    const rows = [...root.querySelectorAll('[data-diff-row]')];

    expect(warn.mock.calls.flat().filter((entry) => String(entry).includes('955'))).toHaveLength(0);
    expect(rows.map((row) => row.getAttribute('data-diff-kind'))).toEqual([
      'removed',
      'added',
      'added',
    ]);
    expect(rows.map((row) => row.getAttribute('data-diff-path'))).toEqual([
      '/required_cases',
      '/required_cases',
      '/required_cases',
    ]);
  });
  it('loads selected snapshots and reports target selection', async () => {
    const { fixture, root } = await render();
    const selected = vi.fn();
    fixture.componentInstance.targetChanged.subscribe(selected);
    await choose(fixture, root, '#policy-diff-target', 'Revision 1');
    expect(selected).toHaveBeenCalledWith('a');
    expect(store.loadBody).toHaveBeenCalledWith('a');
    expect(root.querySelectorAll('[data-diff-row]')).toHaveLength(0);
    expect(root.querySelector('[data-policy-diff]')?.textContent).toMatch(/\S/);
  });
  it('keeps the pickers on the revision the reader chose and reloads the comparison', async () => {
    const { fixture, root } = await render();
    store.loadBody.mockClear();
    await choose(fixture, root, '#policy-diff-base', 'Revision 2');
    expect(root.querySelector('#policy-diff-base')?.textContent).toContain('Revision 2');
    expect(store.loadBody).toHaveBeenCalledWith('b');
    expect(root.querySelectorAll('[data-diff-row]')).toHaveLength(0);
  });
  it('shows empty without fetching when fewer than two revisions exist', async () => {
    store.revisions.set([head]);
    const { root } = await render();
    expect(store.loadBody).not.toHaveBeenCalled();
    expect(root.querySelector('[data-policy-diff]')?.textContent).toMatch(/\S/);
    expect(root.querySelector<HTMLButtonElement>('#policy-diff-base')?.disabled).toBe(true);
  });
  it('shows a failed body read with a manual retry', async () => {
    store.loadBody.mockRejectedValue(new ApiRequestError(failure));
    const { fixture, root } = await render();
    const alert = root.querySelector('[role="alert"]');
    expect(alert?.textContent).toContain(failure.message);
    expect(alert?.querySelector('code')?.textContent).toBe(failure.code);
    // Server text is rendered as text: the message has no markup of its own on the page.
    expect(root.querySelector('b')).toBeNull();
    store.loadBody.mockImplementation((id) => Promise.resolve(id === 'a' ? previous : head));
    root.querySelector<HTMLButtonElement>('[data-policy-diff] button')?.click();
    await settle(fixture);
    expect(root.querySelector('[role="alert"]')).toBeNull();
    expect(root.querySelectorAll('[data-diff-row]').length).toBeGreaterThan(0);
  });
  it('renders a truncated notice and repeats the array pointer for every added set member', async () => {
    // The real diff, not a stub: 2100 added cases are one row each (set semantics) at one pointer,
    // and the diff's own row cap is what truncates the list.
    const added = Array.from({ length: 2100 }, (_, index) => `case-${index}`);
    store.loadBody.mockImplementation((id) =>
      Promise.resolve(
        id === 'a'
          ? { ...previous, body: { critical_cases: [] } }
          : { ...head, body: { critical_cases: added } },
      ),
    );
    const { root } = await render();
    const rows = root.querySelectorAll('[data-diff-row]');
    expect(rows).toHaveLength(2000);
    expect(rows[0]?.getAttribute('data-diff-path')).toBe('/critical_cases');
    expect(rows[1]?.getAttribute('data-diff-path')).toBe('/critical_cases');
    expect(rows[0]?.getAttribute('data-diff-kind')).toBe('added');
    expect(rows[0]?.textContent).toContain('case-0');
    expect(rows[1]?.textContent).toContain('case-1');
    expect(root.querySelector('[data-policy-diff-truncated]')?.textContent).toMatch(/\S/);
  });
  it('clips a rendered row label to the same budget as its values, keeping the raw pointer', async () => {
    // Pointer labels use the same display budget as values, without altering the raw path.
    const longKey = 'k'.repeat(MAX_DIFF_VALUE_CHARS * 2);
    store.loadBody.mockImplementation((id) =>
      Promise.resolve(
        id === 'a' ? { ...previous, body: { [longKey]: 1 } } : { ...head, body: { [longKey]: 2 } },
      ),
    );

    const { root } = await render();

    const row = root.querySelector('[data-diff-row]');
    expect(row?.getAttribute('data-diff-path')).toBe(`/${longKey}`);
    const label = row?.querySelector('code')?.textContent ?? '';
    expect(label.length).toBeLessThanOrEqual(MAX_DIFF_VALUE_CHARS);
    expect(label).toContain('…');
    expect(label).not.toContain(longKey);
  });
  it('offers line breaks only after separators, keeping the path text unchanged', async () => {
    store.loadBody.mockImplementation((id: string) =>
      Promise.resolve(
        id === 'a'
          ? { ...previous, body: { collection_timeout_minutes: 1 } }
          : { ...head, body: { collection_timeout_minutes: 2 } },
      ),
    );

    const { root } = await render();

    const code = root.querySelector('[data-diff-row] code');
    expect(code?.textContent?.trim()).toBe('/collection_timeout_minutes');
    expect([...(code?.querySelectorAll('span') ?? [])].map((part) => part.textContent)).toEqual([
      '/',
      'collection_',
      'timeout_',
      'minutes',
    ]);
    expect(code?.querySelectorAll('wbr')).toHaveLength(4);
  });
  it('marks loading and ignores a response after destruction', async () => {
    let resolveBody: ((body: PolicyRevisionDto) => void) | undefined;
    store.loadBody.mockImplementation(
      () =>
        new Promise((resolve) => {
          resolveBody = resolve;
        }),
    );
    const { fixture, root } = await render();
    expect(root.querySelector('[data-policy-diff] [aria-busy]')?.getAttribute('aria-busy')).toBe(
      'true',
    );
    fixture.destroy();
    resolveBody?.(head);
    await Promise.resolve();
    expect(root.querySelectorAll('[data-diff-row]')).toHaveLength(0);
  });
});
