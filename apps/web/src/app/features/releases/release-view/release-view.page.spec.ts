import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { ReleaseDecision, ReleaseDetail } from '@evidgate/sdk';

import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { ReleaseViewPage } from './release-view.page';
import {
  DIGEST,
  evaluated,
  missing,
  refusal,
  releaseDecision,
  releaseDetail,
} from './release-view.testing';

/** Every mark a passing result is drawn with. */
const PASSING = '[data-tone="success"], .status-pill--success';

class PageHarness extends ComponentHarness {
  static hostSelector = 'app-release-view-page';
  readonly text = async () => (await this.host()).text();
  readonly aggregate = this.locatorForOptional('[data-summary="assessment"] app-release-aggregate');
  readonly summaryPasses = this.locatorForAll(
    ...['assessment', 'completeness'].map((card) => `[data-summary="${card}"] :is(${PASSING})`),
  );
  readonly rows = this.locatorForAll('[data-row-id]');
  readonly workerPasses = this.locatorForAll(`[data-row-id="api"] :is(${PASSING})`);
  readonly worker = this.locatorForOptional('[data-row-id="api"]');
  readonly decisionPanel = this.locatorForOptional('[data-decision-forbidden]');
  readonly releasePanel = this.locatorForOptional('[data-release-forbidden]');
  notice(name: string) {
    return this.locatorForOptional(`[data-notice="${name}"]`)();
  }
}

describe('ReleaseViewPage', () => {
  provideLayoutTestStubs();
  const get = vi.fn<(id: string) => Promise<ReleaseDetail>>();
  const decision = vi.fn<(id: string) => Promise<ReleaseDecision>>();

  beforeEach(() => {
    get.mockReset().mockResolvedValue(releaseDetail());
    decision.mockReset().mockResolvedValue(releaseDecision());
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([{ path: 'releases/:releaseId', component: ReleaseViewPage }]),
        { provide: ReleasesDataService, useValue: { get, decision } },
      ],
    });
  });

  async function open(): Promise<PageHarness> {
    const router = await RouterTestingHarness.create();
    await router.navigateByUrl('/releases/rel-1');
    await router.fixture.whenStable();
    return TestbedHarnessEnvironment.loader(router.fixture).getHarness(PageHarness);
  }

  it('shows a passing chip for a complete stored PASS', async () => {
    const page = await open();
    expect(await (await page.aggregate())?.getAttribute('data-aggregate')).toBe('PASS');
    expect(await page.summaryPasses()).not.toHaveLength(0);
  });

  it.each([
    ['PASS', 'not-passing'],
    ['FAIL', 'FAIL'],
    ['INCONCLUSIVE', 'INCONCLUSIVE'],
  ] as const)(
    'never draws a missing component as passing under stored %s',
    async (stored, shown) => {
      decision.mockResolvedValue(
        releaseDecision({
          decision: stored,
          completeness: 'incomplete',
          components: [evaluated('web'), missing('api')],
        }),
      );
      const page = await open();
      expect(await (await page.aggregate())?.getAttribute('data-aggregate')).toBe(shown);
      expect(await page.summaryPasses()).toHaveLength(0);
      expect(await page.workerPasses()).toHaveLength(0);
      expect(await (await page.worker())?.text()).toContain('Missing');
      expect(await page.notice('missing')).not.toBeNull();
    },
  );

  it('draws no passing chip for a PASS the components do not back, and says why', async () => {
    decision.mockResolvedValue(releaseDecision({ components: [evaluated('web')] }));
    const page = await open();
    expect(await (await page.aggregate())?.getAttribute('data-aggregate')).toBe('not-passing');
    expect(await page.summaryPasses()).toHaveLength(0);
    expect(await (await page.notice('contradicted'))?.text()).toContain('a component is missing');
  });

  it('keeps components and names decision:read when the decision read is refused', async () => {
    decision.mockRejectedValue(refusal('forbidden', 403));
    const page = await open();
    expect(await (await page.decisionPanel())?.text()).toContain('decision:read');
    expect(await page.rows()).toHaveLength(2);
    expect(await (await page.aggregate())?.getAttribute('data-aggregate')).toBe('withheld');
    expect(await page.text()).toContain('No access');
    expect(await page.text()).not.toMatch(/Not evaluated|Pending|No release evaluation/);
  });

  it('names run:read and shows no component when the release read is refused', async () => {
    get.mockRejectedValue(refusal('forbidden', 403));
    const page = await open();
    expect(await (await page.releasePanel())?.text()).toContain('run:read');
    expect(await page.rows()).toHaveLength(0);
    expect(await page.text()).not.toContain('PASS');
  });

  it('words a pending release as not evaluated, with no evaluated time', async () => {
    decision.mockResolvedValue(
      releaseDecision({
        status: 'pending',
        decision: null,
        id: null,
        completeness: null,
        components: null,
        created_at: null,
      }),
    );
    const page = await open();
    expect(await (await page.aggregate())?.getAttribute('data-aggregate')).toBe('pending');
    expect(await page.notice('pending')).not.toBeNull();
    expect(await page.text()).not.toMatch(/No access|Evaluated:/);
  });

  it('reads a label-only component as label-only, not as missing evidence or a stale digest', async () => {
    get.mockResolvedValue(
      releaseDetail({
        components: [
          { component_key: 'web', digest: DIGEST },
          { component_key: 'api', label: 'worker-image' },
        ],
      }),
    );
    decision.mockResolvedValue(
      releaseDecision({
        decision: 'INCONCLUSIVE',
        completeness: 'incomplete',
        reasons: ['component_run_unbound'],
        components: [evaluated('web'), missing('api')],
      }),
    );
    const page = await open();
    const row = await (await page.worker())?.text();
    expect(row).toContain('Label only');
    expect(row).toContain('worker-image');
    expect(row).not.toMatch(/Missing|No eligible run|different build/);
    expect(await page.notice('missing')).toBeNull();
    expect(await page.notice('mismatch')).toBeNull();
    expect(await page.notice('label-only')).not.toBeNull();
  });

  it('states that an empty release is not a pass', async () => {
    get.mockResolvedValue(releaseDetail({ components: [], bound_runs: [] }));
    decision.mockResolvedValue(
      releaseDecision({ decision: 'PASS', completeness: 'incomplete', components: [] }),
    );
    const page = await open();
    expect(await page.text()).toContain('An empty matrix is not a pass.');
    expect(await page.summaryPasses()).toHaveLength(0);
  });
});
