import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, signal } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap } from '@angular/router';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { PolicyPage } from './policy.page';
import { FakePolicyStore, PolicyOverviewHarness, revision } from './policy.page.test-support';
import { PolicyStore } from './policy.store';

provideLayoutTestStubs();

function stored(): string {
  return Array.from({ length: localStorage.length }, (_, index) => localStorage.key(index))
    .map((key) => `${key}=${localStorage.getItem(key ?? '')}`)
    .join(' ');
}

describe('Policy page View dialog across reloads', () => {
  let store: FakePolicyStore;
  const desktop = signal(true);
  const currentOrg = signal<{ id: string } | null>({ id: 'org' });
  const currentProject = signal<{ id: string } | null>(null);
  const projects = signal([{ id: 'project' }]);

  beforeEach(() => {
    store = new FakePolicyStore();
    currentOrg.set({ id: 'org' });
    currentProject.set(null);
    projects.set([{ id: 'project' }]);
    TestBed.configureTestingModule({
      providers: [
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { queryParamMap: convertToParamMap({}) } },
        },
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
          useValue: { currentOrg, currentProject, projects, has: () => true },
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
    const harness = await TestbedHarnessEnvironment.harnessForFixture(
      fixture,
      PolicyOverviewHarness,
    );
    return { fixture, harness };
  }

  async function open() {
    const { fixture, harness } = await render();
    await (await harness.viewRevision()).click();
    fixture.detectChanges();
    await fixture.whenStable();
    return { fixture, harness };
  }

  async function escape(fixture: ComponentFixture<PolicyPage>): Promise<void> {
    document
      .querySelector('[data-policy-view-dialog]')
      ?.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', keyCode: 27, bubbles: true }));
    fixture.detectChanges();
    await fixture.whenStable();
  }

  it('keeps the selected revision by id across refresh and unsettled reloads, then says it is gone', async () => {
    const { fixture, harness } = await open();
    expect(await (await harness.viewDialog()).text()).toContain(revision.id);
    store.revisions.set([{ ...revision, revision_no: 3 }]);
    fixture.detectChanges();
    await fixture.whenStable();
    expect(await (await harness.viewDialog()).text()).toContain(revision.id);
    store.phase.set('loading');
    store.revisions.set([]);
    fixture.detectChanges();
    await fixture.whenStable();
    expect(await harness.optionalViewDialog()).not.toBeNull();
    expect(await (await harness.viewDialog()).text()).toContain(revision.id);
    store.phase.set('not_found');
    fixture.detectChanges();
    await fixture.whenStable();
    const gone = await harness.optionalViewDialog();
    expect(gone).not.toBeNull();
    expect(await gone?.text()).toContain('Record no longer available');
    expect(await gone?.text()).toContain('This record is no longer in the list.');
    expect(await gone?.text()).not.toContain(revision.id);
    store.phase.set('ready');
    store.revisions.set([revision]);
    fixture.detectChanges();
    await fixture.whenStable();
    expect(await (await harness.viewDialog()).text()).toContain(revision.id);
  });

  it('returns focus to the row View button when the dialog closes after a refresh', async () => {
    const { fixture, harness } = await open();
    store.revisions.set([{ ...revision, revision_no: 4 }]);
    fixture.detectChanges();
    await fixture.whenStable();
    const current = document.querySelector(`[data-policy-view][data-record-id="${revision.id}"]`);
    expect(current).not.toBeNull();
    await escape(fixture);
    expect(await harness.optionalViewDialog()).toBeNull();
    await vi.waitFor(() => expect(document.activeElement).toBe(current));
  });

  it('returns focus to the list heading when the revision is gone and the dialog closes', async () => {
    const { fixture, harness } = await open();
    store.phase.set('ready');
    store.revisions.set([]);
    fixture.detectChanges();
    await fixture.whenStable();
    const heading = document.querySelector('#heading');
    await escape(fixture);
    expect(await harness.optionalViewDialog()).toBeNull();
    await vi.waitFor(() => expect(document.activeElement).toBe(heading));
  });

  it('never shows a revision of another organization after scope changes', async () => {
    const logged = [
      vi.spyOn(console, 'log'),
      vi.spyOn(console, 'warn'),
      vi.spyOn(console, 'error'),
    ];
    store.reset.mockImplementation(() => {
      store.revisions.set([]);
      store.phase.set('idle');
    });
    const { fixture, harness } = await open();
    currentOrg.set({ id: 'other-org' });
    fixture.detectChanges();
    await fixture.whenStable();
    const dialog = await harness.optionalViewDialog();
    expect(dialog).not.toBeNull();
    expect(await dialog?.text()).toContain('Record no longer available');
    expect(await dialog?.text()).not.toContain(revision.id);
    expect(stored()).not.toContain(revision.id);
    expect(logged.map((spy) => JSON.stringify(spy.mock.calls)).join(' ')).not.toContain(
      revision.id,
    );
    const heading = document.querySelector('#heading');
    await escape(fixture);
    await vi.waitFor(() => expect(document.activeElement).toBe(heading));
  });
});
