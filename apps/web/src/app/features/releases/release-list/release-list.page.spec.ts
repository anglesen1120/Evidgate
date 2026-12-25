import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { ReleasePage, ReleaseSummary } from '@evidgate/sdk';

import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { refusal } from '../release-view/release-view.testing';
import { ReleaseListPage } from './release-list.page';

function summary(id: string, patch: Partial<ReleaseSummary> = {}): ReleaseSummary {
  return {
    release_id: id,
    name: `Release ${id}`,
    state: 'active',
    created_at: '2026-12-01T00:00:00Z',
    component_count: 2,
    decision_status: 'aggregated',
    decision: 'PASS',
    completeness: 'complete',
    ...patch,
  };
}

class ListHarness extends ComponentHarness {
  static hostSelector = 'app-release-list-page';
  readonly text = async () => (await this.host()).text();
  readonly rows = this.locatorForAll('[data-row-id]');
  readonly panel = this.locatorForOptional('[data-release-forbidden]');
  aggregate(id: string) {
    return this.locatorFor(`[data-row-id="${id}"] app-release-aggregate`)();
  }
  passes(id: string) {
    return this.locatorForAll(
      `[data-row-id="${id}"] app-release-aggregate [data-tone="success"]`,
      `[data-row-id="${id}"] .status-pill--success`,
    )();
  }
}

describe('ReleaseListPage', () => {
  provideLayoutTestStubs();
  const list = vi.fn<() => Promise<ReleasePage>>();

  beforeEach(() => {
    list.mockReset();
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([{ path: 'projects/:projectId/releases', component: ReleaseListPage }]),
        { provide: ReleasesDataService, useValue: { list } },
      ],
    });
  });

  async function open(): Promise<ListHarness> {
    const router = await RouterTestingHarness.create();
    await router.navigateByUrl('/projects/p-1/releases');
    await router.fixture.whenStable();
    return TestbedHarnessEnvironment.loader(router.fixture).getHarness(ListHarness);
  }

  it('draws a pass only for a complete stored PASS, and words each other state as its own', async () => {
    list.mockResolvedValue({
      next_cursor: null,
      items: [
        summary('ok'),
        summary('short', { completeness: 'incomplete' }),
        summary('failed', { decision: 'FAIL', completeness: 'incomplete' }),
        summary('unsure', { decision: 'INCONCLUSIVE', completeness: 'incomplete' }),
        summary('waiting', { decision_status: 'pending', decision: null, completeness: null }),
        summary('hidden', { decision_status: null, decision: null, completeness: null }),
      ],
    });
    const page = await open();
    expect(await page.passes('ok')).not.toHaveLength(0);
    for (const id of ['short', 'failed', 'unsure', 'waiting', 'hidden']) {
      expect(await page.passes(id), id).toHaveLength(0);
    }
    expect(await (await page.aggregate('short')).getAttribute('data-aggregate')).toBe(
      'not-passing',
    );
    expect(await (await page.aggregate('waiting')).text()).toContain('Pending');
    const hidden = await (await page.aggregate('hidden')).text();
    expect(hidden).toContain('No access');
    expect(hidden).not.toMatch(/Not evaluated|Pending/);
    expect(await page.text()).toContain('decision:read');
  });

  it('says there are no releases for an empty project', async () => {
    list.mockResolvedValue({ items: [], next_cursor: null });
    const page = await open();
    expect(await page.text()).toContain('No releases yet');
    expect(await page.rows()).toHaveLength(0);
  });

  it('names run:read when the list read is refused', async () => {
    list.mockRejectedValue(refusal('forbidden', 403));
    const page = await open();
    expect(await (await page.panel())?.text()).toContain('run:read');
  });
});
