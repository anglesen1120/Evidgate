import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap } from '@angular/router';
import { SessionStore } from '../../../core/session/session.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { PolicyPage } from './policy.page';
import { FakePolicyStore, PolicyOverviewHarness, revision } from './policy.page.test-support';
import { PolicyStore } from './policy.store';

provideLayoutTestStubs();

describe('PolicyPage refusal boundaries', () => {
  let store: FakePolicyStore;
  const desktop = signal(true);
  const currentOrg = signal<{ id: string } | null>({ id: 'org' });
  const currentProject = signal<{ id: string } | null>(null);
  const projects = signal([{ id: 'project' }]);
  beforeEach(() => {
    store = new FakePolicyStore();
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
    return { fixture };
  }
  it('keeps a viewed revision open on refusal with gone copy and shows it again after recovery', async () => {
    const { fixture } = await render();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(
      fixture,
      PolicyOverviewHarness,
    );
    await (await harness.viewRevision()).click();
    expect(await harness.optionalViewDialog()).not.toBeNull();
    store.revisions.set([]);
    store.openedRevision.set(null);
    store.phase.set('not_found');
    const gone = await harness.optionalViewDialog();
    expect(gone).not.toBeNull();
    expect(await gone?.text()).toContain('Record no longer available');
    expect(await gone?.text()).toContain('This record is no longer in the list.');
    expect(await gone?.text()).not.toContain(revision.id);
    store.revisions.set([revision]);
    store.phase.set('ready');
    const recovered = await harness.optionalViewDialog();
    expect(recovered).not.toBeNull();
    expect(await recovered?.text()).toContain(revision.id);
  });
  it.each([
    { kind: 'forbidden', status: 403 },
    { kind: 'unauthenticated', status: 401 },
    { kind: 'not_found', status: 404 },
  ] as const)('hides $kind details behind not-found copy', async ({ kind, status }) => {
    store.phase.set('not_found');
    store.revisions.set([]);
    store.loadError.set({
      kind,
      status,
      code: `distinctive_${kind}_code`,
      message: `Distinctive ${kind} refusal message`,
      requestId: 'distinctive-refusal-request',
      retryable: false,
      details: [{ path: 'distinctive-refusal-path', reason: 'distinctive-refusal-reason' }],
      retryAfterSeconds: null,
    });
    const { fixture } = await render();
    const harness = await TestbedHarnessEnvironment.harnessForFixture(
      fixture,
      PolicyOverviewHarness,
    );
    const text = await (await harness.host()).text();
    expect(text).toContain('Revision not found.');
    expect(text).not.toContain('distinctive_');
    expect(text).not.toContain('Distinctive');
    expect(text).not.toContain('distinctive-refusal');
    expect(store.loadError()?.kind).toBe(kind);
  });
});
