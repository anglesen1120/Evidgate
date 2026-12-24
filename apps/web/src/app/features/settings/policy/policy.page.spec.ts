import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap } from '@angular/router';
import type { PolicyRevisionDto } from '@evidgate/sdk';
import type { ApiError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { PolicyPage } from './policy.page';
import {
  activation,
  FakePolicyStore,
  PolicyOverviewHarness,
  revision,
} from './policy.page.test-support';
import { rootElement } from './policy-reads.test-support';
import { PolicyStore } from './policy.store';

provideLayoutTestStubs();

describe('PolicyPage', () => {
  let store: FakePolicyStore;
  const canWrite = signal(true);
  const desktop = signal(true);
  const currentOrg = signal<{ id: string } | null>({ id: 'org' });
  const currentProject = signal<{ id: string } | null>(null);
  const projects = signal([{ id: 'project' }]);
  const route = { snapshot: { queryParamMap: convertToParamMap({}) } };
  beforeEach(() => {
    store = new FakePolicyStore();
    canWrite.set(true);
    desktop.set(true);
    currentOrg.set({ id: 'org' });
    currentProject.set(null);
    projects.set([{ id: 'project' }]);
    route.snapshot.queryParamMap = convertToParamMap({});
    TestBed.configureTestingModule({
      providers: [
        { provide: ActivatedRoute, useValue: route },
        {
          provide: NarrowMutationPolicy,
          useValue: {
            canMutate: desktop,
            narrow: computed(() => !desktop()),
            allowsMutation: () => desktop(),
          },
        },
        {
          provide: SessionStore,
          useValue: {
            currentOrg,
            currentProject,
            projects,
            has: (code: string) => code === 'policy:write' && canWrite(),
          },
        },
      ],
    });
    TestBed.overrideComponent(PolicyPage, {
      set: { providers: [{ provide: PolicyStore, useValue: store }] },
    });
  });
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.restoreAllMocks();
  });
  async function render() {
    const fixture = TestBed.createComponent(PolicyPage);
    fixture.detectChanges();
    await fixture.whenStable();
    return { fixture, root: rootElement(fixture) };
  }
  it('keeps compact authored tab labels with complete accessible names and unbroken targets', async () => {
    const { fixture, root } = await render();
    const tabs = Array.from(root.querySelectorAll<HTMLButtonElement>('[role="tab"]'));
    expect(tabs.map((tab) => tab.textContent?.trim())).toEqual(['Values', 'Compare', 'Activation']);
    expect(tabs[0]?.getAttribute('aria-selected')).toBe('true');
    expect(tabs.map((tab) => tab.getAttribute('aria-label') ?? tab.textContent?.trim())).toEqual([
      'Values',
      'Compare revisions',
      'Activation',
    ]);
    for (const tab of tabs) {
      expect(tab.classList.contains('whitespace-nowrap')).toBe(true);
      expect(tab.classList.contains('min-w-max')).toBe(true);
      expect(tab.classList.contains('flex-auto')).toBe(true);
    }
    const compareTab = tabs[1];
    if (!compareTab) throw new Error('Expected the policy comparison tab');
    compareTab.click();
    await fixture.whenStable();
    expect(compareTab.getAttribute('aria-selected')).toBe('true');
  });
  it('says why publishing cannot act instead of offering a control that does nothing', async () => {
    store.phase.set('loading');
    const { fixture, root } = await render();
    const button = () => root.querySelector<HTMLButtonElement>('[data-policy-publish-open]');
    const reason = () => root.querySelector('[data-policy-publish-blocked]');
    expect(button()?.disabled).toBe(true);
    expect(button()?.getAttribute('aria-describedby')).toBe(reason()?.id);
    expect(reason()?.textContent).toContain('after the revisions load');
    store.phase.set('error');
    await fixture.whenStable();
    expect(reason()?.textContent).toContain('could not be read');
    store.phase.set('ready');
    await fixture.whenStable();
    expect(button()?.disabled).toBe(false);
    expect(button()?.getAttribute('aria-describedby')).toBeNull();
    expect(reason()).toBeNull();
  });
  it('words the activation note by the mode that is actually in force', async () => {
    const { fixture, root } = await render();
    const tab = root.querySelectorAll<HTMLButtonElement>('[role="tab"]')[2];
    tab?.click();
    await fixture.whenStable();
    const note = () => root.querySelector('[data-policy-activation-note]')?.textContent?.trim();
    expect(note()).toContain('Advisory mode');
    store.reads.activation.set({ phase: 'empty', value: null, error: null });
    await fixture.whenStable();
    expect(note()).toBe('Publishing never rewrites prior decisions.');
  });
  it.each([true, false])(
    'bounds the UUID lookup by expected content while retaining the full value with write grant %s',
    async (writable) => {
      canWrite.set(writable);
      route.snapshot.queryParamMap = convertToParamMap({ revision: revision.id });
      const { root } = await render();
      const input = root.querySelector<HTMLInputElement>('#policy-revision-id');
      expect(input?.value).toBe(revision.id);
      expect(input?.getAttribute('maxlength')).toBeNull();
      expect(input?.classList.contains('font-mono')).toBe(true);
      const field = input?.parentElement;
      expect(field?.classList.contains('w-full')).toBe(true);
      expect(field?.classList.contains('md:w-[40ch]')).toBe(false);
      expect(input?.classList.contains('md:w-[44ch]')).toBe(true);
      expect(input?.classList.contains('max-w-full')).toBe(true);
      expect(field?.classList.contains('md:max-w-full')).toBe(true);
      expect(field?.classList.contains('flex-1')).toBe(false);
      expect(field?.classList.contains('max-w-[40ch]')).toBe(false);
      expect(root.querySelector('[data-policy-open]')).not.toBeNull();
    },
  );
  it('uses an h2 heading and shows revision metadata with the activation mode', async () => {
    const { root } = await render();
    expect(root.querySelector('h2#heading')?.textContent).toMatch(/\S/);
    expect(root.querySelector('h1')).toBeNull();
    expect(root.getAttribute('data-policy-phase')).toBe('ready');
    expect(root.querySelector('[data-policy-revision]')?.getAttribute('data-revision-no')).toBe(
      '2',
    );
    expect(root.querySelector('[data-policy-mode]')?.getAttribute('data-mode')).toBe('advisory');
    expect(root.querySelector('[data-policy-publish-open]')).not.toBeNull();
  });
  it('shows only independently readable facts in the revision overview', async () => {
    const { fixture } = await render();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(
      fixture,
      PolicyOverviewHarness,
    );
    expect(await (await harness.mode())?.text()).toContain('advisory');
    expect(await (await harness.head())?.text()).toContain('2');
    expect(await (await harness.activeNumber())?.text()).toBe('2');
    store.reads.activation.set({
      phase: 'ready',
      value: { ...activation, policy_revision_id: 'outside-the-loaded-page' },
      error: null,
    });
    expect(await harness.activeNumber()).toBeNull();
    store.reads.activation.set({ phase: 'forbidden', value: null, error: null });
    expect(await harness.mode()).toBeNull();
    expect(await harness.head()).not.toBeNull();
    store.reads.head.set({ phase: 'empty', value: null, error: null });
    expect(await harness.head()).toBeNull();
  });

  it('keeps both activation cards as Unavailable when the activation read fails', async () => {
    store.reads.activation.set({
      phase: 'error',
      value: null,
      error: {
        kind: 'unavailable',
        status: 503,
        code: 'service_unavailable',
        message: 'a dependency is busy',
        requestId: null,
        retryable: true,
        details: [],
        retryAfterSeconds: null,
      },
    });
    const { fixture } = await render();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(
      fixture,
      PolicyOverviewHarness,
    );
    expect(await (await harness.active())?.text()).toBe('Unavailable');
    expect(await (await harness.mode())?.text()).toBe('Unavailable');
    expect(await harness.head()).not.toBeNull();
  });

  it('shows the no-activation state without hiding the revisions', async () => {
    store.reads.activation.set({ phase: 'empty', value: null, error: null });
    const { root } = await render();
    expect(root.querySelector('[data-policy-activation-empty]')).not.toBeNull();
    expect(root.querySelectorAll('[data-policy-revision]')).toHaveLength(1);
  });
  it('retries both project reads from the summary retry control', async () => {
    store.reads.head.set({
      phase: 'error',
      value: null,
      error: {
        kind: 'unavailable',
        status: 503,
        code: 'unavailable',
        message: 'a dependency is busy',
        requestId: null,
        retryable: true,
        details: [],
        retryAfterSeconds: null,
      },
    });
    const { fixture, root } = await render();
    root.querySelector<HTMLButtonElement>('[data-policy-reads-retry]')?.click();
    await fixture.whenStable();
    // The summary retry re-reads the project's own facts; the list keeps its own reload control.
    expect(store.reads.retry).toHaveBeenCalledTimes(1);
    expect(store.reload).not.toHaveBeenCalled();
  });
  it('keeps the summary retry inert while a reload is in flight', async () => {
    store.reads.head.set({
      phase: 'error',
      value: null,
      error: {
        kind: 'unavailable',
        status: 503,
        code: 'unavailable',
        message: 'a dependency is busy',
        requestId: null,
        retryable: true,
        details: [],
        retryAfterSeconds: null,
      },
    });
    store.phase.set('loading');
    const { root } = await render();
    const retry = root.querySelector<HTMLButtonElement>('[data-policy-reads-retry]');
    expect(retry?.getAttribute('aria-disabled')).toBe('true');
    expect(retry?.disabled).toBe(false);
  });
  it('omits publish control entirely without policy:write', async () => {
    canWrite.set(false);
    const { root } = await render();
    expect(root.querySelector('[data-policy-publish-open]')).toBeNull();
    expect(root.querySelector('[data-policy-publish-dialog]')).toBeNull();
    expect(root.querySelector('#policy-publish-body')).toBeNull();
    expect(root.querySelector('[data-policy-publish-submit]')).toBeNull();
    expect(root.querySelector('app-policy-publish-dialog')).toBeNull();
    root.querySelector<HTMLButtonElement>('[data-policy-view]')?.click();
    await vi.waitFor(() =>
      expect(document.querySelector('[data-policy-view-dialog]')).not.toBeNull(),
    );
    expect(store.loadBody).toHaveBeenCalledWith(revision.id);
  });
  it('forwards initial revision query parameter to the store validator', async () => {
    route.snapshot.queryParamMap = convertToParamMap({ revision: revision.id });
    const { root } = await render();
    expect(root.querySelector<HTMLInputElement>('#policy-revision-id')?.value).toBe(revision.id);
    expect(store.open).toHaveBeenCalledExactlyOnceWith(revision.id);
  });
  it('does not open anything without a revision query parameter', async () => {
    store.phase.set('idle');
    store.revisions.set([]);
    store.headRevisionId.set(null);
    const { root } = await render();
    expect(store.open).not.toHaveBeenCalled();
    expect(store.loadBody).not.toHaveBeenCalled();
    expect(root.querySelector('[hlmAlert]')?.textContent).toContain('No revision selected');
  });
  it('lets the store validate manual revision entry and never puts a policy body in the URL', async () => {
    const { fixture, root } = await render();
    const input = root.querySelector<HTMLInputElement>('#policy-revision-id');
    if (!input) throw new Error('Expected revision entry');
    input.value = 'not-a-uuid';
    input.dispatchEvent(new Event('input'));
    root.querySelector<HTMLButtonElement>('[data-policy-open]')?.click();
    await fixture.whenStable();
    expect(store.open).toHaveBeenCalledExactlyOnceWith('not-a-uuid');
    expect(route.snapshot.queryParamMap.has('body')).toBe(false);
  });
  it('renders a generic error with a retry when the failure carries no typed error', async () => {
    store.phase.set('error');
    store.revisions.set([]);
    const { fixture, root } = await render();
    const alert = root.querySelector('[data-policy-error-generic]');
    expect(alert?.getAttribute('role')).toBe('alert');
    expect(alert?.textContent).toMatch(/\S/);
    const retry = alert?.querySelector<HTMLButtonElement>('[data-policy-retry]');
    expect(retry).not.toBeNull();
    expect(retry?.textContent).toMatch(/\S/);
    retry?.click();
    await fixture.whenStable();
    expect(store.reload).toHaveBeenCalledTimes(1);
  });
  it('keeps the server error verbatim instead of the generic message when typed', async () => {
    const error: ApiError = {
      kind: 'validation',
      status: 422,
      code: 'policy_revision_refused',
      message: 'Server message verbatim.',
      details: [{ path: '/flaky_budget', reason: 'Out of range.' }],
      requestId: null,
      retryable: false,
      retryAfterSeconds: null,
    };
    store.phase.set('error');
    store.revisions.set([]);
    store.loadError.set(error);
    const { root } = await render();
    expect(root.querySelector('[data-policy-error-generic]')).toBeNull();
    const alert = root.querySelector('[role="alert"]');
    expect(alert?.textContent).toContain(error.code);
    expect(alert?.textContent).toContain(error.message);
    expect(alert?.textContent).toContain('/flaky_budget');
  });
  it.each(['created', 'unchanged'] as const)(
    'announces the revision number after %s and closes the dialog',
    async (kind) => {
      store.publish.mockResolvedValue({ kind, revision });
      const { fixture, root } = await render();
      root.querySelector<HTMLButtonElement>('[data-policy-publish-open]')?.click();
      await fixture.whenStable();
      const body = document.querySelector<HTMLTextAreaElement>('#policy-publish-body');
      expect(body?.value).toBe(JSON.stringify(revision.body, null, 2));
      document.querySelector<HTMLElement>('#policy-publish-consent')?.click();
      await fixture.whenStable();
      document.querySelector<HTMLButtonElement>('[data-policy-publish-submit]')?.click();
      await fixture.whenStable();
      const status = root.querySelector('[data-policy-published]');
      expect(status?.textContent).toMatch(/\S/);
      expect(status?.textContent).toContain(String(revision.revision_no));
      expect(status?.closest('[role="status"]')).not.toBeNull();
      expect(document.querySelector('[data-policy-publish-dialog]')).toBeNull();
      expect(store.publish).toHaveBeenCalledTimes(1);
    },
  );
  it.each(['org', 'project', 'membership'])(
    'clears the draft and stale view on %s scope changes',
    async (scope) => {
      store.reset.mockImplementation(() => {
        store.projectId.set(null);
        store.revisions.set([]);
        store.phase.set('idle');
        store.headRevisionId.set(null);
      });
      const { fixture, root } = await render();
      root.querySelector<HTMLButtonElement>('[data-policy-publish-open]')?.click();
      await fixture.whenStable();
      if (scope === 'org') currentOrg.set({ id: 'other-org' });
      if (scope === 'project') currentProject.set({ id: 'other-project' });
      if (scope === 'membership') projects.set([]);
      await fixture.whenStable();
      expect(store.reset).toHaveBeenCalledTimes(1);
      expect(document.querySelector('[data-policy-publish-dialog]')).toBeNull();
      expect(document.querySelector('#policy-publish-body')).toBeNull();
      expect(root.querySelectorAll('[data-policy-revision]')).toHaveLength(0);
      expect(store.publish).not.toHaveBeenCalled();
    },
  );
  it('requests one next page and keeps the dialog open with gone copy when the selected row leaves the page', async () => {
    store.hasMore.set(true);
    const { fixture } = await render();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(
      fixture,
      PolicyOverviewHarness,
    );
    await (await harness.more()).click();
    expect(store.loadMore).toHaveBeenCalledTimes(1);
    store.page.set(2);
    await (await harness.viewRevision()).click();
    store.revisions.set([{ ...revision, id: 'later', revision_no: 3 }]);
    expect(await (await harness.comparison()).text()).toContain('Revision 2');
    const dialogText = await (await harness.viewDialog()).text();
    expect(dialogText).toContain('Record no longer available');
    expect(dialogText).toContain('This record is no longer in the list.');
    expect(dialogText).not.toContain(revision.id);
    expect(dialogText).not.toContain('later');
    expect(store.page()).toBe(2);
    expect(store.open).not.toHaveBeenCalled();
    expect(store.reload).not.toHaveBeenCalled();
    fixture.destroy();
    expect(store.reset).toHaveBeenCalledTimes(1);
  });
  it('opens an already loaded revision after loading the next page fails', async () => {
    store.hasMore.set(true);
    store.loadMore.mockImplementationOnce(() => {
      store.phase.set('error');
      return Promise.resolve();
    });
    const { fixture } = await render();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(
      fixture,
      PolicyOverviewHarness,
    );
    await (await harness.more()).click();
    expect(await (await harness.host()).getAttribute('data-policy-phase')).toBe('error');
    await (await harness.viewRevision()).click();
    expect(await (await harness.viewDialog()).text()).toContain(revision.id);
    expect(store.loadBody).toHaveBeenCalledWith(revision.id);
  });
  it('announces loading, labels the revision field and disables actions until the read completes', async () => {
    store.phase.set('loading');
    store.revisions.set([]);
    const { fixture, root } = await render();
    expect(root.querySelector('label[for="policy-revision-id"]')?.textContent).toContain(
      'Revision ID',
    );
    const status = root.querySelector('app-loading-pattern [role="status"][aria-live="polite"]');
    expect(status).not.toBeNull();
    expect(status?.closest('[aria-busy="true"]')).toBeNull();
    expect(root.querySelector('app-loading-pattern [aria-busy="true"]')).not.toBeNull();
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(status?.textContent).toContain('Loading revisions');
    });
    expect(root.querySelector('[hlmSkeleton]')?.getAttribute('aria-hidden')).toBe('true');
    expect(root.querySelector<HTMLInputElement>('#policy-revision-id')?.disabled).toBe(true);
    expect(root.querySelector<HTMLButtonElement>('[data-policy-open]')?.disabled).toBe(true);
    expect(root.querySelector<HTMLButtonElement>('[data-policy-publish-open]')?.disabled).toBe(
      true,
    );
  });
  it('selects a revision from the history and shows its complete body without reopening the list', async () => {
    const previous: PolicyRevisionDto = {
      ...revision,
      id: 'previous',
      revision_no: 1,
      state: 'retired',
      body: { flaky_budget: 0 },
    };
    store.revisions.set([previous, revision]);
    store.loadBody.mockImplementation((...args: unknown[]) =>
      Promise.resolve(args[0] === previous.id ? previous : revision),
    );
    const { fixture, root } = await render();
    const trigger = root.querySelector<HTMLButtonElement>(
      '[data-revision-no="1"] [data-policy-view]',
    );
    trigger?.focus();
    trigger?.click();
    await fixture.whenStable();
    const dialog = document.querySelector<HTMLElement>('[role="dialog"]');
    expect(root.querySelector('[data-revision-no="1"][data-policy-selected]')).not.toBeNull();
    expect(dialog?.querySelector('[data-policy-selected-metadata]')?.textContent).toContain(
      previous.id,
    );
    expect(dialog?.textContent).toContain(previous.hash);
    expect(dialog?.textContent).toContain('Retired');
    expect(dialog?.querySelector('time')?.getAttribute('datetime')).toBe(previous.created_at);
    expect(dialog?.querySelector('[data-policy-field="flaky_budget"]')?.textContent).toContain('0');
    dialog?.dispatchEvent(
      new KeyboardEvent('keydown', { key: 'Escape', keyCode: 27, bubbles: true }),
    );
    await vi.waitFor(() => expect(document.querySelector('[role="dialog"]')).toBeNull());
    expect(document.activeElement).toBe(trigger);
    expect(store.open).not.toHaveBeenCalled();
  });
  it('retains narrow inspection and refuses a publish opener captured before resize', async () => {
    const { fixture, root } = await render();
    const opener = root.querySelector<HTMLButtonElement>('[data-policy-publish-open]');
    desktop.set(false);
    opener?.click();
    await fixture.whenStable();
    expect(root.querySelector('[data-policy-publish-open]')).toBeNull();
    expect(root.querySelector('[data-policy-narrow-notice]')?.textContent).toContain(
      'Desktop required',
    );
    expect(root.querySelector('[data-policy-open]')).not.toBeNull();
    root.querySelector<HTMLButtonElement>('[data-policy-view]')?.click();
    await fixture.whenStable();
    expect(document.querySelector('[role="dialog"] [data-policy-values]')).not.toBeNull();
    expect(document.querySelector('[data-policy-publish-dialog]')).toBeNull();
    expect(store.publish).not.toHaveBeenCalled();
  });
});
