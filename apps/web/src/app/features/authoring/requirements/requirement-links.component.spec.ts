import { ComponentHarness, type HarnessLoader } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { RequirementCoverageResponse } from '@evidgate/sdk';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequirementCoverageStore } from './requirement-coverage.store';
import { RequirementEditorStore } from './requirement-editor.store';
import { RequirementLinksComponent } from './requirement-links.component';
import { REQUIREMENT_LINKS_COPY as copy } from './requirement-links.copy';
import { RequirementsRoute } from './requirements-route';
import { fakeRoute, headOf, NARROW_ALLOWED } from './requirements.testing';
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

  async text(): Promise<string> {
    return (await this.host()).text();
  }

  async hasButton(label: string): Promise<boolean> {
    for (const button of await this.buttons()) {
      if ((await button.text()) === label) {
        return true;
      }
    }
    return false;
  }

  async clickButton(label: string): Promise<void> {
    for (const button of await this.buttons()) {
      if ((await button.text()) === label) {
        await button.click();
        return;
      }
    }
    throw new Error(`No button labelled "${label}"`);
  }
}

class UnlinkDialogHarness extends ComponentHarness {
  static hostSelector = 'hlm-dialog-content';
  readonly cancel = this.locatorForOptional('[data-unlink-cancel]');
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
    readStale: signal(false),
    staleOnly,
    setStaleOnly: (value: boolean) => staleOnly.set(value),
    targets: () => current()?.targets ?? [],
    cases: () => current()?.cases ?? [],
    canLink: signal(true),
    hasNextCases: () => false,
    hasPreviousCases: () => false,
    nextCases: () => undefined,
    previousCases: () => undefined,
    reload: () => undefined,
    unlink: vi.fn().mockResolvedValue(true),
  };
}

let rootLoader: HarnessLoader;

async function mount(store: ReturnType<typeof coverageStore>): Promise<LinksHarness> {
  TestBed.configureTestingModule({
    imports: [RequirementLinksComponent],
    providers: [
      provideZonelessChangeDetection(),
      { provide: RequirementsRoute, useValue: store.route },
      { provide: RequirementCoverageStore, useValue: store },
      {
        provide: RequirementEditorStore,
        useValue: { base: signal(headOf()), removed: signal(false) },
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

    expect(await harness.hasButton(copy.viewTarget)).toBe(true);
    expect(await harness.hasButton(copy.unlinkTitle)).toBe(false);
  });

  it('does not unlink when confirmation is declined', async () => {
    const store = coverageStore(response);
    const harness = await mount(store);

    await harness.clickButton(copy.unlinkTitle);
    const dialog = await rootLoader.getHarness(UnlinkDialogHarness);
    const cancel = await dialog.cancel();
    await cancel?.click();

    expect(store.unlink).not.toHaveBeenCalled();
  });
});
