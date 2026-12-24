import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection, signal, type WritableSignal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { RequirementCoverageResponse } from '@evidgate/sdk';
import { RequirementCoverageComponent } from './requirement-coverage.component';
import { REQUIREMENT_COVERAGE_COPY as copy } from './requirement-coverage.copy';
import { RequirementCoverageStore } from './requirement-coverage.store';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';

provideLayoutTestStubs();

class CoverageHarness extends ComponentHarness {
  static hostSelector = 'app-requirement-coverage';
  readonly labels = this.locatorForAll('.coverage-item dt');
  readonly values = this.locatorForAll('.coverage-item dd');
  readonly retry = this.locatorForAll('[data-coverage-retry]');
  readonly stale = this.locatorForOptional('[data-coverage-stale]');
  readonly unknown = this.locatorForOptional('[data-coverage-unknown]');
  readonly empty = this.locatorForOptional('[data-coverage-empty]');
  readonly itemNoCases = this.locatorForOptional('[data-coverage-item-no-cases]');
  readonly results = this.locatorForOptional('[data-coverage-results]');
  readonly noResults = this.locatorForOptional('[data-coverage-no-results]');
  readonly buttons = this.locatorForAll('button');

  async text(): Promise<string> {
    return (await this.host()).text();
  }

  async value(label: string): Promise<string | null> {
    const texts = await Promise.all((await this.labels()).map((element) => element.text()));
    const index = texts.indexOf(label);
    if (index < 0) {
      return null;
    }
    const cell = (await this.values()).at(index);
    return cell ? cell.text() : null;
  }

  async clickRetry(): Promise<void> {
    const button = (await this.retry()).at(0);
    if (!button) {
      throw new Error('no retry control rendered');
    }
    await button.click();
  }
}

interface CoverageStoreMock {
  view: WritableSignal<RequirementCoverageResponse | undefined>;
  status: WritableSignal<string>;
  error: WritableSignal<unknown>;
  readStale: WritableSignal<boolean>;
  refused: WritableSignal<boolean>;
  reload: ReturnType<typeof vi.fn>;
}

const view: RequirementCoverageResponse = {
  requirement_id: 'r1',
  head_version_id: 'v2',
  head_version_no: 2,
  linked_case_count: 5,
  approved_case_count: 1,
  link_count: 3,
  stale_link_count: 1,
  reviewed_stale_link_count: 0,
  result_source_available: true,
  result_counts: { total: 5, passed: 2, failed: 1, blocked: 0, skipped: 0, not_executed: 2 },
  targets: [],
  targets_truncated: false,
  cases: [],
  next_code: null,
};

function coverageStore(
  options: {
    view?: RequirementCoverageResponse;
    status?: string;
    error?: unknown;
    readStale?: boolean;
    refused?: boolean;
  } = {},
): CoverageStoreMock {
  const current = signal<RequirementCoverageResponse | undefined>(options.view);
  return {
    view: current,
    status: signal(options.status ?? 'ready'),
    error: signal(options.error ?? null),
    readStale: signal(options.readStale ?? false),
    refused: signal(options.refused ?? false),
    reload: vi.fn(),
  };
}

async function mount(store: CoverageStoreMock): Promise<CoverageHarness> {
  TestBed.configureTestingModule({
    imports: [RequirementCoverageComponent],
    providers: [
      provideZonelessChangeDetection(),
      { provide: RequirementCoverageStore, useValue: store },
    ],
  });
  const fixture = TestBed.createComponent(RequirementCoverageComponent);
  fixture.detectChanges();
  await fixture.whenStable();
  return TestbedHarnessEnvironment.harnessForFixture(fixture, CoverageHarness);
}

describe('RequirementCoverageComponent', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('shows server totals only, with no page-local count among them', async () => {
    const harness = await mount(coverageStore({ view }));

    expect(await harness.value(copy.linkedCases)).toBe('5');
    expect(await harness.value(copy.approvedCases)).toBe('1');
    expect(await harness.labels()).toHaveLength(10);
    expect(await harness.value(copy.reviewedStaleLinks)).toBe('0');
    expect(await harness.value(copy.pinnedTargets)).toBe('3');
    expect(await harness.value(copy.staleLinks)).toBe('1');
  });

  it('keeps retained counts on a failed refresh, names it, and offers retry', async () => {
    const store = coverageStore({
      view,
      status: 'error',
      error: new Error('network'),
      readStale: true,
    });
    const harness = await mount(store);

    const stale = await harness.stale();
    expect(stale).not.toBeNull();
    expect(await stale?.text()).toContain(copy.staleNotice);
    expect(await harness.value(copy.linkedCases)).toBe('5');

    await harness.clickRetry();
    expect(store.reload).toHaveBeenCalled();
  });

  it('shows Unknown result state with retry and no counts or verdict when the shape is unknown', async () => {
    const store = coverageStore({ status: 'error', error: new Error('shape'), refused: true });
    const harness = await mount(store);

    expect(await harness.unknown()).not.toBeNull();
    expect(await harness.text()).toContain(copy.unknownTitle);
    expect(await harness.value(copy.linkedCases)).toBeNull();
    expect(await harness.text()).not.toMatch(/\bPASS(ED)?\b/);

    await harness.clickRetry();
    expect(store.reload).toHaveBeenCalled();
  });

  it('names linked items with no reachable cases instead of unlinked or covered', async () => {
    const one = await mount(
      coverageStore({ view: { ...view, cases: [], linked_case_count: 0, link_count: 1 } }),
    );
    expect(await one.itemNoCases()).not.toBeNull();
    expect(await one.text()).toContain(copy.itemOnlyOne);
    expect(await one.empty()).toBeNull();
    TestBed.resetTestingModule();

    const many = await mount(
      coverageStore({ view: { ...view, cases: [], linked_case_count: 0, link_count: 3 } }),
    );
    expect(await many.text()).toContain(copy.itemOnlyMany(3));
  });

  it('shows the unlinked empty state when there are no links', async () => {
    const harness = await mount(
      coverageStore({
        view: {
          ...view,
          link_count: 0,
          linked_case_count: 0,
          approved_case_count: 0,
          stale_link_count: 0,
          cases: [],
        },
      }),
    );

    expect(await harness.empty()).not.toBeNull();
    expect(await harness.itemNoCases()).toBeNull();
  });

  it('labels each closed-run count and says it is not a release decision', async () => {
    const harness = await mount(coverageStore({ view }));

    expect(await harness.value(copy.passed)).toBe('2');
    expect(await harness.value(copy.failed)).toBe('1');
    expect(await harness.value(copy.blocked)).toBe('0');
    expect(await harness.value(copy.skipped)).toBe('0');
    expect(await harness.value(copy.notExecuted)).toBe('2');
    expect(await harness.text()).toContain(copy.resultsNote);
    expect(await harness.noResults()).toBeNull();
  });

  it('says there is no result to show when no case is linked, instead of five zeros', async () => {
    const harness = await mount(
      coverageStore({
        view: {
          ...view,
          linked_case_count: 0,
          result_counts: {
            total: 0,
            passed: 0,
            failed: 0,
            blocked: 0,
            skipped: 0,
            not_executed: 0,
          },
        },
      }),
    );

    expect(await harness.noResults()).not.toBeNull();
    expect(await harness.results()).toBeNull();
    expect(await harness.value(copy.passed)).toBeNull();
    expect(await harness.text()).not.toContain(copy.resultsNote);
  });

  it('stays read-only: no write controls, and only retry is offered on refresh failure', async () => {
    const healthy = await mount(coverageStore({ view }));
    expect(await healthy.buttons()).toHaveLength(0);
    TestBed.resetTestingModule();

    const failed = await mount(
      coverageStore({ view, status: 'error', error: new Error('network'), readStale: true }),
    );
    const buttons = await failed.buttons();
    expect(buttons).toHaveLength(1);
    expect(await buttons[0]?.text()).toBe(copy.retry);
  });
});
