import { TestKey } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import {
  ActivatedRoute,
  Router,
  convertToParamMap,
  type ParamMap,
  type NavigationExtras,
} from '@angular/router';
import { BehaviorSubject } from 'rxjs';
import type { AuditListResponse } from '@evidgate/sdk';
import {
  entry,
  refused,
  deferred,
  FakeAuditDataService,
  AuditSummaryHarness,
  openOptions,
} from './audit-page.test-support';
import { AuditDataService } from '../../../core/data/audit-data.service';
import { ApiRequestError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { AuditPage } from './audit.page';
import { AuditStore, EMPTY_AUDIT_FILTERS } from './audit.store';

provideLayoutTestStubs();

describe('AuditPage', () => {
  let data: FakeAuditDataService;
  const org = signal<{ id: string } | null>({ id: 'org1' });
  const query = new BehaviorSubject<ParamMap>(convertToParamMap({}));
  const navigate = vi.fn((_commands: unknown[], extras: NavigationExtras) => {
    query.next(convertToParamMap(extras.queryParams ?? {}));
    return Promise.resolve(true);
  });
  let routeData: Record<string, unknown>;
  const providers = () => [
    provideZonelessChangeDetection(),
    { provide: AuditDataService, useValue: data },
    { provide: SessionStore, useValue: { currentOrg: org, projects: () => [], has: () => false } },
    { provide: Router, useValue: { navigate } },
    {
      provide: ActivatedRoute,
      useFactory: () => ({ queryParamMap: query, snapshot: { data: routeData } }),
    },
  ];
  beforeEach(() => {
    query.next(convertToParamMap({}));
    navigate.mockClear();
    routeData = {};
    data = new FakeAuditDataService();
    org.set({ id: 'org1' });
    TestBed.configureTestingModule({ imports: [AuditPage], providers: providers() });
  });
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.restoreAllMocks();
    vi.useRealTimers();
  });
  async function render() {
    const fixture = TestBed.createComponent(AuditPage);
    await fixture.whenStable();
    const store = fixture.debugElement.injector.get(AuditStore);
    return { fixture, store, root: fixture.nativeElement as HTMLElement };
  }
  it('summarizes only loaded audit rows, separately from the export bound and scope', async () => {
    data.list.mockResolvedValueOnce({
      items: [entry('member'), entry('operator', { actor_type: 'platform_operator' })],
      next_cursor: 'more',
    });
    const { fixture } = await render();
    const summary = await TestbedHarnessEnvironment.harnessForFixture(fixture, AuditSummaryHarness);
    expect(await Promise.all((await summary.values()).map((cell) => cell.text()))).toEqual([
      '2',
      '1',
      '10,000',
      'Organization',
    ]);
    expect(data.list).toHaveBeenCalledOnce();
  });
  function input(root: HTMLElement, name: string, value: string): void {
    const field = root.querySelector<HTMLInputElement>(`input[name="${name}"]`);
    if (!field) throw new Error(`Expected input ${name}`);
    field.value = value;
    field.dispatchEvent(new Event('input', { bubbles: true }));
  }
  function submit(root: HTMLElement): void {
    const form = root.querySelector('#audit-filter-panel form') ?? root.querySelector('form');
    if (!form) throw new Error('Expected audit filters form');
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
  }
  async function chooseActor(
    fixture: ComponentFixture<AuditPage>,
    root: HTMLElement,
    label: string,
  ): Promise<void> {
    root.querySelector<HTMLButtonElement>('#audit-actor')?.click();
    await fixture.whenStable();
    const option = [...document.querySelectorAll<HTMLElement>('[role="option"]')].find(
      (item) => item.textContent?.trim() === label,
    );
    if (!option) throw new Error(`Expected actor option ${label}`);
    option.click();
    await fixture.whenStable();
  }
  it('replays all five URL filters without a second fetch or an unapplied export draft', async () => {
    query.next(
      convertToParamMap({
        actor_type: 'system',
        action: 'run.create',
        object_type: 'run',
        from: '2026-11-01T01:30:00-05:00',
        to: '2026-11-01T08:00:00Z',
      }),
    );
    const { fixture, root, store } = await render();
    expect(store.filters()).toEqual({
      actorType: 'system',
      action: 'run.create',
      objectType: 'run',
      projectId: '',
      from: '2026-11-01T06:30:00.000Z',
      to: '2026-11-01T08:00:00.000Z',
    });
    expect(root.querySelector('#audit-export-draft-hint')).toBeNull();
    expect(data.list).toHaveBeenCalledTimes(1);
    query.next(convertToParamMap({ action: 'auth.login' }));
    await fixture.whenStable();
    expect(store.filters()).toEqual({ ...EMPTY_AUDIT_FILTERS, action: 'auth.login' });
    expect(data.list).toHaveBeenCalledTimes(2);
    expect(navigate).not.toHaveBeenCalled();
  });
  it('loads the current organization into a real scoped store and flags support activity', async () => {
    const { root } = await render();
    expect(data.list).toHaveBeenCalledWith('org1', { limit: 20 });
    expect(root.getAttribute('data-audit-phase')).toBe('ready');
    expect(root.querySelectorAll('[data-audit-row]')).toHaveLength(2);
    expect(root.querySelector('[data-audit-support="true"]')?.textContent).toContain(
      'Support access',
    );
  });
  it('submits a labelled form with bounded inputs and maps local date inputs to UTC filters', async () => {
    const { fixture, store } = await render();
    await openOptions(fixture);
    const root = document.body;
    const load = vi.spyOn(store, 'load');
    await chooseActor(fixture, root, 'CI producer');
    input(root, 'action', 'run.created');
    input(root, 'objectType', 'run');
    input(root, 'from', '2026-10-20T10:30');
    input(root, 'to', '2026-10-21T10:30');
    submit(root);
    await fixture.whenStable();
    expect(load).toHaveBeenLastCalledWith('org1', {
      actorType: 'ci_producer',
      action: 'run.created',
      objectType: 'run',
      projectId: '',
      from: new Date('2026-10-20T10:30').toISOString(),
      to: new Date('2026-10-21T10:30').toISOString(),
    });
    const [commands, extras] = navigate.mock.lastCall ?? [];
    expect(commands).toEqual([]);
    expect(extras?.queryParamsHandling).toBe('merge');
    expect(extras?.queryParams).toMatchObject({
      actor_type: 'ci_producer',
      action: 'run.created',
      object_type: 'run',
    });
    await openOptions(fixture);
    expect(root.querySelector('[name="action"]')?.getAttribute('maxlength')).toBe('128');
    expect(root.querySelector('[name="objectType"]')?.getAttribute('maxlength')).toBe('64');
    expect(root.querySelectorAll('form label')).toHaveLength(5);
    expect(root.querySelector('button[type="submit"]')).not.toBeNull();
    expect(root.querySelector('#audit-actor')?.textContent).toContain('CI producer');
    expect(root.querySelector('label[for="audit-actor"]')).not.toBeNull();
  });
  it('keeps exact-code examples visibly associated with both technical filters', async () => {
    const { fixture } = await render();
    await openOptions(fixture);
    const root = document.body;
    for (const [name, id, example] of [
      ['action', 'audit-action-hint', 'auth.login'],
      ['objectType', 'audit-object-hint', 'policy_revision'],
    ]) {
      expect(root.querySelector(`[name="${name}"]`)?.getAttribute('aria-describedby')).toBe(id);
      expect(root.querySelector(`#${id}`)?.textContent).toContain(example);
    }
  });

  it('blocks unapplied export, states the applied scope, and clears stale completion on filter edits', async () => {
    const { fixture, root, store } = await render();
    await store.exportCsv('org1');
    fixture.detectChanges();
    expect(root.querySelector('[data-audit-export-done]')?.textContent).toContain(
      'Exported 2 rows.',
    );
    const exportCsv = vi.spyOn(store, 'exportCsv').mockResolvedValue(null);
    input(root, 'action', 'auth.login');
    await fixture.whenStable();
    const action = root.querySelector<HTMLButtonElement>('[data-audit-export]');
    expect(action?.disabled).toBe(true);
    action?.click();
    expect(exportCsv).not.toHaveBeenCalled();
    expect(root.querySelector('[data-audit-export-done]')).toBeNull();
    expect(root.querySelector('#audit-export-draft-hint')?.textContent).toContain('Apply or clear');
    expect(root.querySelector('app-audit-export dl')?.textContent).not.toContain('auth.login');
    submit(root);
    await fixture.whenStable();
    expect(action?.disabled).toBe(false);
    expect(root.querySelector('app-audit-export dl')?.textContent).toContain('auth.login');
    expect(root.querySelector('#audit-export-draft-hint')).toBeNull();
    input(root, 'action', 'run.create');
    await fixture.whenStable();
    expect(action?.disabled).toBe(true);
    root.querySelector<HTMLButtonElement>('[data-filter-clear]')?.click();
    await fixture.whenStable();
    expect(action?.disabled).toBe(false);
    expect(root.querySelector('[data-audit-export-done]')).toBeNull();
  });
  it('blocks reversed dates inline without calling load and accepts equal boundaries', async () => {
    const { fixture, store } = await render();
    await openOptions(fixture);
    const root = document.body;
    const load = vi.spyOn(store, 'load');
    for (const name of ['from', 'to']) {
      expect(root.querySelector(`[name="${name}"]`)?.getAttribute('aria-describedby')).toBe(
        `audit-${name}-hint`,
      );
    }
    expect(root.querySelector('#audit-from-hint')?.textContent).toMatch(/\S/);
    input(root, 'from', '2026-10-22T10:30');
    input(root, 'to', '2026-10-21T10:30');
    submit(root);
    await fixture.whenStable();
    expect(load).not.toHaveBeenCalled();
    expect(root.querySelector('#audit-range-error')?.getAttribute('role')).toBe('alert');
    expect(root.querySelector('[name="from"]')?.getAttribute('aria-invalid')).toBe('true');
    for (const name of ['from', 'to']) {
      expect(root.querySelector(`[name="${name}"]`)?.getAttribute('aria-describedby')).toBe(
        `audit-${name}-hint audit-range-error`,
      );
    }
    expect(root.querySelector('#audit-range-error')?.textContent).toMatch(/\S/);
    input(root, 'to', '2026-10-22T10:30');
    submit(root);
    await fixture.whenStable();
    expect(load).toHaveBeenCalledTimes(1);
    expect(root.querySelector('#audit-range-error')).toBeNull();
    await openOptions(fixture);
    for (const name of ['from', 'to']) {
      expect(root.querySelector(`[name="${name}"]`)?.getAttribute('aria-describedby')).toBe(
        `audit-${name}-hint`,
      );
    }
  });
  it('clears every filter and reloads the first page explicitly', async () => {
    const { fixture, root, store } = await render();
    input(root, 'action', 'run.created');
    submit(root);
    await fixture.whenStable();
    const load = vi.spyOn(store, 'load');
    root.querySelector<HTMLButtonElement>('[data-filter-clear]')!.click();
    await fixture.whenStable();
    expect(load).toHaveBeenLastCalledWith('org1', EMPTY_AUDIT_FILTERS);
    expect((root.querySelector('[name="action"]') as HTMLInputElement).value).toBe('');
  });
  it('reloads on organization switch, resets filters and excludes old rows', async () => {
    const { fixture, root, store } = await render();
    input(root, 'action', 'run.created');
    submit(root);
    await fixture.whenStable();
    data.list.mockResolvedValueOnce({
      items: [entry('new-org', { actor_id: 'new-member' })],
      next_cursor: null,
    });
    const load = vi.spyOn(store, 'load');
    org.set({ id: 'org2' });
    await fixture.whenStable();
    expect(load).toHaveBeenLastCalledWith('org2', EMPTY_AUDIT_FILTERS);
    expect(root.textContent).toContain('new-member');
    expect(root.textContent).not.toContain('member1');
    expect((root.querySelector('[name="action"]') as HTMLInputElement).value).toBe('');
  });
  it('opens actor choices from the keyboard and dismisses without applying a filter', async () => {
    const { fixture, store } = await render();
    const load = vi.spyOn(store, 'load');
    await openOptions(fixture);
    const trigger = document.querySelector<HTMLButtonElement>('#audit-actor');
    if (!trigger) throw new Error('Expected actor picker');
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
    expect(document.activeElement).toBe(trigger);
    expect(load).not.toHaveBeenCalled();
  });
  it('shows shared loading state while the first page is pending', async () => {
    const pending = deferred<AuditListResponse>();
    data.list.mockReturnValueOnce(pending.promise);
    const fixture = TestBed.createComponent(AuditPage);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    const loading = root.querySelector('app-loading-pattern');
    expect(loading).not.toBeNull();
    expect(loading?.textContent?.trim()).toBe('');
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(loading?.textContent).toContain('Loading audit activity…');
    });
    expect(root.querySelector('[data-audit-row]')).toBeNull();
    expect(root.querySelector('[data-audit-summary]')).toBeNull();
    expect(root.querySelector('app-audit-recent-changes')).toBeNull();
    pending.resolve({ items: [], next_cursor: null });
    await fixture.whenStable();
  });
  it('renders server error message and code verbatim and retries without an export', async () => {
    data.list.mockRejectedValueOnce(new ApiRequestError(refused));
    const { fixture, root } = await render();
    expect(root.textContent).toContain(refused.message);
    expect(root.textContent).toContain(refused.code);
    expect(root.querySelector('b')).toBeNull();
    root.querySelector<HTMLButtonElement>('app-error-pattern button')!.click();
    await fixture.whenStable();
    expect(data.list).toHaveBeenCalledTimes(2);
    expect(data.list.mock.calls.every(([, query]) => query.limit === 20)).toBe(true);
    expect(root.querySelector('app-error-pattern')).toBeNull();
  });
  it('uses the shared 429 pattern and waits for Retry-After without automatic retry', async () => {
    data.list.mockRejectedValueOnce(
      new ApiRequestError({
        ...refused,
        kind: 'rate_limited',
        status: 429,
        code: 'audit_rate_limited',
        retryAfterSeconds: 60,
      }),
    );
    const { root } = await render();
    expect(root.querySelector('app-retry-after')).not.toBeNull();
    expect(root.querySelector<HTMLButtonElement>('app-retry-after button')?.disabled).toBe(true);
    expect(root.textContent).toContain(refused.message);
    expect(root.textContent).toContain('audit_rate_limited');
    expect(data.list).toHaveBeenCalledTimes(1);
  });
  it('distinguishes empty from filtered no-match and offers a clear action', async () => {
    data.list.mockResolvedValue({ items: [], next_cursor: null });
    const { fixture, root } = await render();
    expect(root.textContent).toContain('No activity recorded');
    input(root, 'action', 'missing.action');
    submit(root);
    await fixture.whenStable();
    expect(root.textContent).toContain('No results match these filters');
    const clear = root.querySelector<HTMLButtonElement>('app-empty-pattern button')!;
    expect(clear.textContent).toContain('Clear filters');
    clear.click();
    await fixture.whenStable();
    expect(root.textContent).toContain('No activity recorded');
  });
  it('renders the heading as an h2 under the Settings shell and as the page h1 as a sidebar entry', async () => {
    const tab = await render();
    expect(tab.root.querySelectorAll('h1')).toHaveLength(0);
    expect(tab.root.querySelector('h2')?.textContent).toContain('Audit log');
    TestBed.resetTestingModule();
    routeData = { pageHeadingLevel: 1 };
    TestBed.configureTestingModule({ imports: [AuditPage], providers: providers() });
    const entryPage = await render();
    expect(entryPage.root.querySelectorAll('h1')).toHaveLength(1);
    expect(entryPage.root.querySelector('h1')?.textContent).toContain('Audit log');
    expect(
      [...entryPage.root.querySelectorAll('h2')].map((heading) => heading.textContent?.trim()),
    ).toEqual(['Administrative activity', 'Recent changes']);
  });
  it('reuses one shared server pager below the results without a retained-row cap', async () => {
    const entries = Array.from({ length: 45 }, (_, index) => entry(`row-${index}`));
    data.list.mockImplementation((_org, query, cursor) => {
      const start = Number(cursor ?? 0);
      const end = start + (query.limit ?? 20);
      return Promise.resolve({
        items: entries.slice(start, end),
        next_cursor: end < entries.length ? String(end) : null,
      });
    });
    const { fixture, root, store } = await render();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, AuditSummaryHarness);
    expect(store.rows()).toHaveLength(20);
    expect(root.querySelectorAll('app-data-table-pager')).toHaveLength(1);
    expect(root.querySelector('[data-audit-load-more]')).toBeNull();
    const pager = root.querySelector('app-data-table-pager');
    const table = root.querySelector('app-audit-table');
    if (!pager || !table) throw new Error('Expected the shared pager and table');
    expect(Boolean(pager.compareDocumentPosition(table) & Node.DOCUMENT_POSITION_PRECEDING)).toBe(
      true,
    );
    expect(pager.closest('[hlmTableContainer]')).toBeNull();
    await (await harness.next()).click();
    await fixture.whenStable();
    expect(store.page()).toBe(2);
    expect(store.rows()).toHaveLength(20);
    await (await harness.next()).click();
    await fixture.whenStable();
    expect(store.page()).toBe(3);
    expect(store.rows()).toHaveLength(5);
    await (await harness.previous()).click();
    await fixture.whenStable();
    expect(store.page()).toBe(2);
    expect(store.rows()).toHaveLength(20);
  });
  it('loads the next cursor only explicitly and preserves rows on partial failure with retry', async () => {
    data.list.mockResolvedValueOnce({ items: [entry('first')], next_cursor: 'page2' });
    const { fixture, root, store } = await render();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, AuditSummaryHarness);
    const next = await harness.next();
    data.list.mockRejectedValueOnce(new ApiRequestError(refused));
    await next.click();
    await fixture.whenStable();
    expect(data.list).toHaveBeenLastCalledWith('org1', { limit: 20 }, 'page2');
    expect(root.querySelectorAll('[data-audit-row]')).toHaveLength(1);
    expect(root.querySelector('[data-audit-paging-error]')?.textContent).toContain(refused.message);
    expect(root.querySelector('[data-audit-paging-error]')?.textContent).toContain(refused.code);
    data.list.mockResolvedValueOnce({ items: [entry('second')], next_cursor: null });
    await (await harness.retry()).click();
    await fixture.whenStable();
    expect(root.querySelectorAll('[data-audit-row]')).toHaveLength(1);
    expect(root.querySelector('[data-audit-paging-error]')).toBeNull();
    expect(await next.getAttribute('aria-disabled')).toBe('true');
    expect(await next.getProperty('disabled')).toBe(false);
    await next.focus();
    await next.click();
    await next.sendKeys(TestKey.ENTER);
    expect(await next.isFocused()).toBe(true);
    expect(data.list).toHaveBeenCalledTimes(3);
    expect(store.page()).toBe(2);
    expect(store.rows()).toEqual([entry('second')]);
  });
  it('keeps old activity out of the DOM while organization context is unavailable', async () => {
    const { fixture, root } = await render();
    org.set(null);
    await fixture.whenStable();
    expect(root.querySelector('[data-audit-row]')).toBeNull();
    expect(root.querySelector('app-audit-export')).toBeNull();
    expect(root.querySelector('app-loading-pattern')).not.toBeNull();
  });
  it('disables paging during a pending cursor and announces incremental loading', async () => {
    data.list.mockResolvedValueOnce({ items: [entry('first')], next_cursor: 'page2' });
    const { fixture, root, store } = await render();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, AuditSummaryHarness);
    const button = await harness.next();
    await button.focus();
    const pending = deferred<AuditListResponse>();
    data.list.mockReturnValueOnce(pending.promise);
    await button.click();
    fixture.detectChanges();
    expect(await button.getAttribute('aria-disabled')).toBe('true');
    expect(await button.getProperty('disabled')).toBe(false);
    await button.click();
    await button.sendKeys(TestKey.ENTER);
    expect(await button.isFocused()).toBe(true);
    expect(data.list).toHaveBeenCalledTimes(2);
    expect(store.page()).toBe(1);
    expect(store.rows()).toEqual([entry('first')]);
    expect(root.querySelector('[role="table"]')?.getAttribute('aria-busy')).toBe('true');
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(root.querySelector('app-data-table [data-table-progress]')).not.toBeNull();
      expect(root.querySelector('app-data-table app-live-status')?.textContent?.trim()).toBe('');
    });
    pending.resolve({ items: [entry('second')], next_cursor: null });
    await fixture.whenStable();
    // Zoneless: a fake promise settling is not a pending task, so `whenStable()` can resolve with
    // the view still rendered from `paging() === true` — the store has settled, the DOM has not.
    fixture.detectChanges();
    expect(store.paging()).toBe(false);
    expect(root.querySelector('[role="table"]')?.getAttribute('aria-busy')).toBe('false');
  });
  it('contains an unexpected paging rejection without rendering internal exception text', async () => {
    data.list.mockResolvedValueOnce({ items: [entry('first')], next_cursor: 'page2' });
    const { fixture, root } = await render();
    data.list.mockRejectedValueOnce(new Error('internal diagnostic'));
    root.querySelector<HTMLButtonElement>('[data-page="next"]')!.click();
    await fixture.whenStable();
    expect(root.querySelectorAll('[data-audit-row]')).toHaveLength(1);
    expect(root.querySelector('[data-audit-paging-error]')?.textContent).toContain(
      'The request did not complete, so nothing was confirmed. Try again.',
    );
    expect(root.textContent).not.toContain('internal diagnostic');
  });
});
