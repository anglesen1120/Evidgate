import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type { RequirementListItemDto } from '@evidgate/sdk';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';
import { RequirementsListComponent } from './requirements-list.component';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';
import { fakeRoute, listRow } from './requirements.testing';

provideLayoutTestStubs();

class ListHarness extends ComponentHarness {
  static hostSelector = 'app-requirements-list';
  readonly kindLabel = this.locatorFor('label[for="requirements-kind-filter"]');
  readonly kindTrigger = this.locatorFor('button#requirements-kind-filter');
  readonly reload = this.locatorForOptional('[data-reload]');
  readonly pager = this.locatorForOptional('app-data-table-pager');
  readonly search = this.locatorFor('#requirements-search');
  readonly titleLink = this.locatorFor('app-data-table a');
  private readonly cellElements = this.locatorForAll('app-data-table tbody td');
  async cells(): Promise<string[]> {
    return Promise.all((await this.cellElements()).map((cell) => cell.text()));
  }
  async text(): Promise<string> {
    return (await this.host()).text();
  }
}

async function setup() {
  const rows = signal<readonly RequirementListItemDto[]>([listRow('r1', { kind: 'epic' })]);
  const filteredOut = signal(false);
  const route = fakeRoute();
  const store = {
    status: signal<'loading' | 'ready' | 'error'>('ready'),
    rows,
    visibleRows: computed(() => (filteredOut() ? [] : rows())),
    search: signal(''),
    kindFilter: signal('all'),
    filtering: signal(false),
    readStale: signal(false),
    capped: signal(false),
    error: signal(null),
    hasMore: signal(false),
    loadingMore: signal(false),
    moreError: signal(null),
    pageSize: signal(20),
    reload: vi.fn(),
  };
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([]),
      { provide: RequirementsStore, useValue: store },
      { provide: RequirementsRoute, useValue: route },
    ],
  });
  const fixture = TestBed.createComponent(RequirementsListComponent);
  const list = await TestbedHarnessEnvironment.harnessForFixture(fixture, ListHarness);
  return { store, rows, route, filteredOut, list };
}

describe('RequirementsListComponent', () => {
  it('names the kind filter and shows the chosen kind in words', async () => {
    const { store, list } = await setup();
    expect(await (await list.kindLabel()).text()).toBe('Kind');
    expect(await (await list.kindTrigger()).text()).toBe('All kinds');
    store.kindFilter.set('acceptance_criterion');
    expect(await (await list.kindTrigger()).text()).toBe('Acceptance criterion');
  });

  it.each(['loading', 'error'] as const)('claims no count while the list is %s', async (status) => {
    const { store, rows, list } = await setup();
    rows.set([]);
    store.status.set(status);
    expect(await list.text()).not.toMatch(/0 of 0|0 loaded/);
    expect(await list.pager()).toBeNull();
  });

  it('counts the loaded rows once the read succeeds', async () => {
    const { list } = await setup();
    expect(await list.text()).toContain('1 of 1 loaded requirements shown');
    expect(await list.pager()).not.toBeNull();
  });

  it('suggests loading more only while the list can still grow', async () => {
    const { store, filteredOut, list } = await setup();
    filteredOut.set(true);
    expect(await list.text()).toContain('Load more to widen the results.');
    expect(await list.text()).toContain('load more requirements to search further');
    store.capped.set(true);
    expect(await list.text()).toContain('Clear the filters to see the requirements kept in view.');
    expect(await list.text()).not.toMatch(/load more/i);
  });

  it('tells only a writer to create or import into an empty project', async () => {
    const { rows, route, list } = await setup();
    rows.set([]);
    expect(await list.text()).toContain('Create the first requirement, or import');
    route.canWrite.set(false);
    expect(await list.text()).toContain('This project has no requirements to show.');
    expect(await list.text()).not.toMatch(/create|import/i);
  });

  it('names each row by stable id and parent, and says Not set for what is empty', async () => {
    const { rows, list } = await setup();
    rows.set([listRow('root', { title: 'Checkout epic' })]);
    let cells = await list.cells();
    expect(cells).toContain('Not set');
    expect(cells.filter((cell) => cell === 'Not set')).toHaveLength(2);

    rows.set([
      listRow('root', { title: 'Checkout epic', external_ref: 'ABC-1' }),
      listRow('child', { parent_requirement_id: 'root', external_ref: 'ABC-2' }),
      listRow('orphan', { parent_requirement_id: 'gone-parent', external_ref: 'ABC-3' }),
    ]);
    cells = await list.cells();
    // Once as the root's own title, once as its child's parent.
    expect(cells.filter((cell) => cell === 'Checkout epic')).toHaveLength(2);
    expect(cells.some((cell) => cell.includes('gone-parent'))).toBe(true);
    expect(cells.filter((cell) => cell === 'Not set')).toHaveLength(1);
    expect(await list.text()).toContain('Parent requirement');
    expect(await list.text()).toContain('Requirement ID');
  });

  it('colours a title link with the link token, not the browser default', async () => {
    const { list } = await setup();
    expect(await (await list.titleLink()).hasClass('text-primary')).toBe(true);
  });

  it('reloads a stale list on request', async () => {
    const { store, list } = await setup();
    expect(await list.reload()).toBeNull();
    store.readStale.set(true);
    await (await list.reload())!.click();
    expect(store.reload).toHaveBeenCalledOnce();
    expect(await (await list.search()).isFocused()).toBe(true);
  });
});
