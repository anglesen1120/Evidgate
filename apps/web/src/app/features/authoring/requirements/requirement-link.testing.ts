import { ComponentHarness, type HarnessLoader } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { RequirementCoverageResponse } from '@evidgate/sdk';
import { vi } from 'vitest';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import type { ApiError } from '../../../core/http/api-error';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { AuthoringDataService } from '../authoring-data.service';
import { RequirementCoverageStore } from './requirement-coverage.store';
import { RequirementEditorStore } from './requirement-editor.store';
import { linkState } from './requirement-link-state';
import { RequirementLinksComponent } from './requirement-links.component';
import { RequirementsRoute } from './requirements-route';
import { fakeRoute, headOf, NARROW_ALLOWED } from './requirements.testing';

export class LinksHarness extends ComponentHarness {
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
  private readonly caseResultPills = this.locatorForAll('[data-case-result] .status-pill__label');
  readonly reviewedRows = this.locatorForAll('[data-reviewed-row]');
  readonly relinkActions = this.locatorForAll('[data-link-relink]');
  readonly dismissActions = this.locatorForAll('[data-link-dismiss]');
  readonly staleCounts = this.locatorForOptional('[data-stale-counts]');
  readonly statusPills = this.locatorForAll('app-status-pill');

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

  async openCase(index = 0): Promise<void> {
    await (await this.caseActions())[index]!.click();
  }

  async caseResults(): Promise<string[]> {
    return Promise.all((await this.caseResultPills()).map((label) => label.text()));
  }
}

export class CaseDialogHarness extends ComponentHarness {
  static hostSelector = 'hlm-dialog-content';
  private readonly pill = this.locatorFor('[data-case-result] .status-pill__label');

  async result(): Promise<string> {
    return (await this.pill()).text();
  }
}

export class UnlinkDialogHarness extends ComponentHarness {
  static hostSelector = 'hlm-dialog-content';
  readonly cancel = this.locatorFor('[data-unlink-cancel]');
  readonly confirm = this.locatorFor('[data-unlink-confirm]');
}

export class AddLinkDialogHarness extends ComponentHarness {
  static hostSelector = 'app-requirement-link-dialog';
  readonly candidate = this.locatorFor('[data-link-candidate]');
  readonly confirm = this.locatorFor('[data-link-confirm]');
}

export class TargetDialogHarness extends ComponentHarness {
  static hostSelector = 'hlm-dialog-content';
  readonly pinned = this.locatorFor('[data-pinned-body]');
  readonly current = this.locatorFor('[data-current-body]');
}

export const response: RequirementCoverageResponse = {
  requirement_id: 'r1',
  head_version_id: 'v2',
  head_version_no: 2,
  linked_case_count: 2,
  approved_case_count: 1,
  link_count: 2,
  stale_link_count: 1,
  reviewed_stale_link_count: 0,
  result_source_available: true,
  result_counts: { total: 2, passed: 1, failed: 0, blocked: 0, skipped: 0, not_executed: 1 },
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
      state: 'requirement_changed',
      review: null,
    },
    {
      link_id: 'l2',
      version_id: 'v2',
      version_no: 2,
      checklist_item_id: null,
      manual_test_case_id: 'c2',
      stale: false,
      state: 'current',
      review: null,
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
      result_availability: 'recorded',
      latest_result: {
        status: 'passed',
        executed_at: '2026-12-20T09:30:00Z',
        manual_run_id: 'run-1',
      },
    },
    {
      case_id: 'c2',
      code: 'TC-2',
      title: 'Sign in',
      state: 'draft',
      checklist_item_id: 'i1',
      link_path: 'via_item',
      automated_case_ids: [],
      result_availability: 'not_executed',
      latest_result: null,
    },
  ],
};

export function coverageStore(view: RequirementCoverageResponse | undefined, route = fakeRoute()) {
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
    targets: () =>
      (current()?.targets ?? []).filter((t) => !staleOnly() || linkState(t) !== 'current'),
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
    staleFailure: signal<ApiError | null>(null),
    dismissStaleFailure: vi.fn(),
    relink: vi.fn().mockResolvedValue(true),
    dismiss: vi.fn().mockResolvedValue(true),
  };
}

export const data = {
  listRequirementVersions: vi.fn(),
  getRequirement: vi.fn(),
};

export async function mount(
  store: ReturnType<typeof coverageStore>,
  removed = false,
): Promise<{ harness: LinksHarness; loader: HarnessLoader }> {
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
  const loader = TestbedHarnessEnvironment.documentRootLoader(fixture);
  const harness = await TestbedHarnessEnvironment.harnessForFixture(fixture, LinksHarness);
  return { harness, loader };
}
