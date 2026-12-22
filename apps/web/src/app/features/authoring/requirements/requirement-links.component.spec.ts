import { ComponentHarness, type HarnessLoader } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { RequirementCoverageResponse } from '@evidgate/sdk';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { AuthoringDataService } from '../authoring-data.service';
import { RequirementCoverageStore } from './requirement-coverage.store';
import { RequirementEditorStore } from './requirement-editor.store';
import { RequirementLinksComponent } from './requirement-links.component';
import { REQUIREMENT_LINKS_COPY as copy } from './requirement-links.copy';
import { RequirementsRoute } from './requirements-route';
import { fakeRoute, headOf, NARROW_ALLOWED, versionRow } from './requirements.testing';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';

provideLayoutTestStubs();

class LinksHarness extends ComponentHarness {
  static hostSelector = 'app-requirement-links';
  readonly buttons = this.locatorForAll('button');
  readonly readOnlyNotice = this.locatorForOptional('[data-read-only]');
  readonly addLink = this.locatorForOptional('[data-link-add]');
  readonly staleView = this.locatorForOptional('[data-stale-view]');
  readonly truncated = this.locatorForOptional('[data-targets-truncated]');
  readonly noLinks = this.locatorForOptional('[data-no-links]');
  readonly noCases = this.locatorForOptional('[data-no-cases]');
  readonly noStaleLinks = this.locatorForOptional('[data-no-stale-links]');
  readonly unknown = this.locatorForOptional('[data-links-unknown]');
  readonly removedNotice = this.locatorForOptional('[data-removed]');
  readonly staleRows = this.locatorForAll('[data-stale-row]');
  readonly unlinkFailed = this.locatorForOptional('[data-unlink-failed]');
  readonly linkStatus = this.locatorFor('[data-link-status]');
  readonly viewActions = this.locatorForAll('[data-target-view]');
  readonly unlinkActions = this.locatorForAll('[data-target-unlink]');
  readonly caseActions = this.locatorForAll('[data-case-view]');

  async text(): Promise<string> {
    return (await this.host()).text();
  }

  async actionNames(): Promise<(string | null)[]> {
    const actions = [
      ...(await this.viewActions()),
      ...(await this.unlinkActions()),
      ...(await this.caseActions()),
    ];
    return Promise.all(actions.map((action) => action.getAttribute('aria-label')));
  }

  async openUnlink(index = 0): Promise<void> {
    await (await this.unlinkActions())[index]!.click();
  }
}

class UnlinkDialogHarness extends ComponentHarness {
  static hostSelector = 'hlm-dialog-content';
  readonly cancel = this.locatorFor('[data-unlink-cancel]');
  readonly confirm = this.locatorFor('[data-unlink-confirm]');
}

class AddLinkDialogHarness extends ComponentHarness {
  static hostSelector = 'app-requirement-link-dialog';
  readonly candidate = this.locatorFor('[data-link-candidate]');
  readonly confirm = this.locatorFor('[data-link-confirm]');
}

class TargetDialogHarness extends ComponentHarness {
  static hostSelector = 'hlm-dialog-content';
  readonly pinned = this.locatorFor('[data-pinned-body]');
  readonly current = this.locatorFor('[data-current-body]');
}

const response: RequirementCoverageResponse = {
  requirement_id: 'r1',
  head_version_id: 'v2',
  head_version_no: 2,
  linked_case_count: 2,
  approved_case_count: 1,
  link_count: 2,
  stale_link_count: 1,
  result_source_available: false,
  targets_truncated: false,
  next_code: null,
  targets: [
    {
      link_id: 'l1',
      version_id: 'v1',
      version_no: 1,
      checklist_item_id: 'i1',
      manual_test_case_id: null,
      stale: true,
    },
    {
      link_id: 'l2',
      version_id: 'v2',
      version_no: 2,
      checklist_item_id: null,
      manual_test_case_id: 'c2',
      stale: false,
    },
  ],
  cases: [
    {
      case_id: 'c1',
      code: 'TC-1',
      title: 'Sign in',
      state: 'approved',
      checklist_item_id: 'i1',
      link_path: 'both',
      automated_case_ids: ['auto-1'],
      result_availability: 'unavailable',
    },
    {
      case_id: 'c2',
      code: 'TC-2',
      title: 'Sign in',
      state: 'draft',
      checklist_item_id: 'i1',
      link_path: 'via_item',
      automated_case_ids: [],
      result_availability: 'unavailable',
    },
  ],
};

function coverageStore(view: RequirementCoverageResponse | undefined, route = fakeRoute()) {
  const current = signal(view);
  const staleOnly = signal(false);
  return {
    route,
    viewport: NARROW_ALLOWED,
    view: current,
    status: signal('ready'),
    error: signal(null),
    refused: signal(false),
    unlinkFailure: signal<unknown>(null),
    readStale: signal(false),
    staleOnly,
    setStaleOnly: (value: boolean) => staleOnly.set(value),
    targets: () => (current()?.targets ?? []).filter((t) => !staleOnly() || t.stale),
    cases: () => current()?.cases ?? [],
    canLink: signal(true),
    hasNextCases: () => false,
    hasPreviousCases: () => false,
    nextCases: () => undefined,
    previousCases: () => undefined,
    reload: () => undefined,
    unlink: vi.fn().mockResolvedValue(true),
    linkBusy: signal(false),
    linkFailure: signal(null),
    reviewRequired: signal(false),
    refusedVersionNo: signal(null),
    linkChanged: signal(true),
    dismissLinkFailure: () => undefined,
    markReviewed: () => undefined,
    link: vi.fn().mockResolvedValue(true),
  };
}

let rootLoader: HarnessLoader;

const data = {
  listRequirementVersions: vi.fn(),
  getRequirement: vi.fn(),
};

async function mount(
  store: ReturnType<typeof coverageStore>,
  removed = false,
): Promise<LinksHarness> {
  TestBed.configureTestingModule({
    imports: [RequirementLinksComponent],
    providers: [
      provideZonelessChangeDetection(),
      { provide: RequirementsRoute, useValue: store.route },
      { provide: RequirementCoverageStore, useValue: store },
      {
        provide: RequirementEditorStore,
        useValue: { base: signal(headOf()), removed: signal(removed) },
      },
      { provide: RequirementsDataService, useValue: data },
      {
        provide: AuthoringDataService,
        useValue: {
          listChecklistItems: vi
            .fn()
            .mockResolvedValue({ items: [{ item_id: 'a', title: 'Item a' }], next_cursor: null }),
        },
      },
      { provide: NarrowMutationPolicy, useValue: NARROW_ALLOWED },
    ],
  });
  const fixture = TestBed.createComponent(RequirementLinksComponent);
  fixture.detectChanges();
  await fixture.whenStable();
  rootLoader = TestbedHarnessEnvironment.documentRootLoader(fixture);
  return TestbedHarnessEnvironment.harnessForFixture(fixture, LinksHarness);
}

describe('RequirementLinksComponent', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('AC3 keeps same-title cases distinct and shows the both-path automated id once', async () => {
    const harness = await mount(coverageStore(response));

    const text = await harness.text();
    expect(text).toContain('TC-1');
    expect(text).toContain('TC-2');
    expect(text.match(/auto-1/g)?.length).toBe(1);
  });

  it('AC4 shows unlinked, draft and approved states and result unavailability without a verdict', async () => {
    const unlinked = await mount(
      coverageStore({
        ...response,
        targets: [],
        cases: [],
        link_count: 0,
        linked_case_count: 0,
        approved_case_count: 0,
      }),
    );
    expect(await unlinked.noLinks()).not.toBeNull();
    expect(await unlinked.noCases()).not.toBeNull();
    TestBed.resetTestingModule();

    const linked = await mount(coverageStore(response));
    const text = await linked.text();
    expect(text).toContain(copy.approvalDraft);
    expect(text).toContain(copy.approvalApproved);
    expect(text).toContain(copy.resultUnavailable);
    expect(text).not.toMatch(/\bPASS(ED)?\b/);
  });

  it('AC8 names read-only, stale-view and truncated states in words', async () => {
    const readOnlyRoute = fakeRoute();
    readOnlyRoute.canWrite.set(false);
    const readOnly = await mount(coverageStore(response, readOnlyRoute));
    expect(await readOnly.readOnlyNotice()).not.toBeNull();
    expect(await readOnly.addLink()).toBeNull();
    TestBed.resetTestingModule();

    const stale = coverageStore(response);
    stale.readStale.set(true);
    const staleHarness = await mount(stale);
    expect(await staleHarness.staleView()).not.toBeNull();
    TestBed.resetTestingModule();

    const truncated = await mount(coverageStore({ ...response, targets_truncated: true }));
    expect(await truncated.truncated()).not.toBeNull();
  });

  it('keeps View available to read-only users', async () => {
    const readOnlyRoute = fakeRoute();
    readOnlyRoute.canWrite.set(false);
    const harness = await mount(coverageStore(response, readOnlyRoute));

    expect(await harness.viewActions()).toHaveLength(2);
    expect(await harness.unlinkActions()).toHaveLength(0);
  });

  it('gives every row action its own name', async () => {
    const harness = await mount(
      coverageStore({
        ...response,
        targets: [
          response.targets[0]!,
          { ...response.targets[0]!, link_id: 'l3', version_no: 2, stale: false },
        ],
      }),
    );

    const names = await harness.actionNames();
    expect(names).toHaveLength(6);
    expect(new Set(names).size).toBe(6);
  });

  it('confirms an unlink on a destructive button with Cancel focused first', async () => {
    const store = coverageStore(response);
    const harness = await mount(store);

    await harness.openUnlink();
    const dialog = await rootLoader.getHarness(UnlinkDialogHarness);
    expect(await (await dialog.cancel()).isFocused()).toBe(true);
    expect(await (await dialog.confirm()).getAttribute('class')).toContain('destructive');
    await (await dialog.cancel()).click();

    expect(store.unlink).not.toHaveBeenCalled();
  });

  it('announces a removed link and moves focus to the surviving heading', async () => {
    const store = coverageStore(response);
    const harness = await mount(store);

    await harness.openUnlink();
    await (await (await rootLoader.getHarness(UnlinkDialogHarness)).confirm()).click();

    expect(store.unlink).toHaveBeenCalledWith('l1');
    expect(await (await harness.linkStatus()).text()).toBe(copy.unlinkDone);
    await vi.waitFor(() => expect(document.activeElement?.id).toBe('requirement-links-title'));
  });

  it('announces an added link only after the dialog has closed', async () => {
    // jsdom runs no animations, so an exit animation is faked to hold the dialog in its closing state.
    let finishExit!: () => void;
    const exit = {
      playState: 'running' as const,
      finished: new Promise<void>((resolve) => (finishExit = resolve)),
    };
    Object.defineProperty(Element.prototype, 'getAnimations', {
      configurable: true,
      value(this: Element) {
        return this.getAttribute('data-state') === 'closed' ? [exit] : [];
      },
    });
    try {
      const store = coverageStore(response);
      const harness = await mount(store);
      const status = await harness.linkStatus();

      await (await harness.addLink())!.click();
      const dialog = await rootLoader.getHarness(AddLinkDialogHarness);
      await (await dialog.candidate()).click();
      await (await dialog.confirm()).click();

      expect(store.link).toHaveBeenCalledTimes(1);
      expect(document.querySelector('hlm-dialog-content')).not.toBeNull();
      expect(await status.text()).toBe('');

      finishExit();

      await vi.waitFor(async () => expect(await status.text()).toBe(copy.linkDone));
      expect(document.querySelector('hlm-dialog-content')).toBeNull();
      expect(await status.getAttribute('role')).toBe('status');
    } finally {
      Reflect.deleteProperty(Element.prototype, 'getAnimations');
    }
  });

  it('shows a refused unlink in the panel without announcing success', async () => {
    const store = coverageStore(response);
    store.unlink.mockImplementation(() => {
      store.unlinkFailure.set({ kind: 'not_found' });
      return Promise.resolve(false);
    });
    const harness = await mount(store);

    await harness.openUnlink();
    await (await (await rootLoader.getHarness(UnlinkDialogHarness)).confirm()).click();

    const alert = await harness.unlinkFailed();
    expect(await alert?.text()).toBe(copy.unlinkFailed);
    expect(await alert?.getAttribute('role')).toBe('alert');
    expect(await (await harness.linkStatus()).text()).toBe('');
  });

  it('refuses an unknown result shape instead of reporting no links', async () => {
    const store = coverageStore(undefined);
    store.refused.set(true);
    store.status.set('error');
    const harness = await mount(store);

    expect(await harness.unknown()).not.toBeNull();
    expect(await harness.noLinks()).toBeNull();
    expect(await harness.noCases()).toBeNull();
  });

  it('says there are no stale links when the filter empties the table', async () => {
    const store = coverageStore({
      ...response,
      stale_link_count: 0,
      targets: [response.targets[1]!],
    });
    store.setStaleOnly(true);
    const harness = await mount(store);

    expect(await harness.noStaleLinks()).not.toBeNull();
    expect(await harness.noLinks()).toBeNull();
  });

  it('offers neither Add link nor Unlink on a removed requirement', async () => {
    const harness = await mount(coverageStore(response), true);

    expect(await harness.addLink()).toBeNull();
    expect(await harness.unlinkActions()).toHaveLength(0);
    expect(await harness.removedNotice()).not.toBeNull();
  });

  it('names both versions on a stale row and compares their text', async () => {
    data.listRequirementVersions.mockResolvedValue({
      items: [versionRow(2), versionRow(1, { body: 'Old <b>text</b>' })],
      next_cursor: null,
    });
    data.getRequirement.mockResolvedValue(headOf({ body: 'New text' }));
    const harness = await mount(coverageStore(response));

    const rows = await harness.staleRows();
    expect(rows).toHaveLength(1);
    expect(await rows[0]!.text()).toBe('Pinned v1 · Current v2 · Requirement changed');

    await (await harness.viewActions())[0]!.click();
    const dialog = await rootLoader.getHarness(TargetDialogHarness);
    const pinned = await dialog.pinned();
    expect(await pinned.text()).toBe('Old <b>text</b>');
    expect(await pinned.getAttribute('tabindex')).toBe('0');
    expect(await (await dialog.current()).text()).toBe('New text');
  });
});
