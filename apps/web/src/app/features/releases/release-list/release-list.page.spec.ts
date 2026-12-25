import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { Component, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import type { ReleasePage, ReleaseSummary } from '@evidgate/sdk';

import { ReleasesDataService } from '../../../core/data/releases-data.service';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { clearReleaseReturnFocus } from '../data/release-return-focus.directive';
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

@Component({ selector: 'app-release-stub', template: '' })
class ReleaseStubComponent {}

class ListHarness extends ComponentHarness {
  static hostSelector = 'app-release-list-page';
  readonly text = async () => (await this.host()).text();
  readonly rows = this.locatorForAll('[data-row-id]');
  readonly panel = this.locatorForOptional('[data-release-forbidden]');
  readonly next = this.locatorFor('button[data-page="next"]');
  readonly previous = this.locatorFor('button[data-page="previous"]');
  link(id: string) {
    return this.locatorFor(`[data-row-id="${id}"] a`)();
  }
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

  afterEach(() => {
    history.replaceState(null, '');
    clearReleaseReturnFocus();
  });

  beforeEach(() => {
    list.mockReset();
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([
          { path: 'projects/:projectId/releases', component: ReleaseListPage },
          { path: 'projects/:projectId/releases/:releaseId', component: ReleaseStubComponent },
        ]),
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

  it('reads page 2 again and focuses its row on the way back from a release', async () => {
    list.mockImplementation((...args: unknown[]) =>
      Promise.resolve(
        (args[1] as { cursor?: string }).cursor === 'c2'
          ? { items: [summary('second')], next_cursor: null }
          : { items: [summary('first')], next_cursor: 'c2' },
      ),
    );
    const router = await RouterTestingHarness.create();
    const loader = TestbedHarnessEnvironment.loader(router.fixture);
    await router.navigateByUrl('/projects/p-1/releases');
    let page = await loader.getHarness(ListHarness);
    await (await page.next()).click();
    await (await page.link('second')).click();
    await router.fixture.whenStable();

    list.mockClear();
    await router.navigateByUrl('/projects/p-1/releases');
    page = await loader.getHarness(ListHarness);
    await new Promise((resolve) => setTimeout(resolve));

    expect(list.mock.calls).toEqual([['p-1', { limit: 20, cursor: 'c2' }]]);
    expect(await (await page.link('second')).isFocused()).toBe(true);
  });

  it('drops the kept place when the list is paged away from it', async () => {
    list.mockResolvedValue({ items: [summary('first')], next_cursor: 'c2' });
    const page = await open();
    history.replaceState({ releaseList: { projectId: 'p-1' } }, '');
    await (await page.next()).click();
    expect(history.state).toEqual({ releaseList: null });
  });

  it('forgets the row to focus once another page is asked for', async () => {
    list.mockResolvedValue({ items: [summary('first')], next_cursor: null });
    const router = await RouterTestingHarness.create();
    const loader = TestbedHarnessEnvironment.loader(router.fixture);
    await router.navigateByUrl('/projects/p-1/releases');
    await (await (await loader.getHarness(ListHarness)).link('first')).click();
    await router.fixture.whenStable();

    history.replaceState(null, '');
    list.mockReset();
    list.mockResolvedValueOnce({ items: [summary('other')], next_cursor: 'c2' });
    list.mockResolvedValueOnce({ items: [summary('first')], next_cursor: null });
    await router.navigateByUrl('/projects/p-1/releases');
    const page = await loader.getHarness(ListHarness);
    await (await page.next()).click();
    await new Promise((resolve) => setTimeout(resolve));

    expect(await (await page.link('first')).isFocused()).toBe(false);
  });
});
