import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { REQUIREMENTS_EDITOR_COPY as copy } from './requirements-editor.copy';
import { flattenRequirements } from './requirements-hierarchy';
import { REQUIREMENTS_LIST_COPY as listCopy } from './requirements-list.copy';
import { RequirementsRoute } from './requirements-route';
import { RequirementsTreeComponent } from './requirements-tree.component';
import { REQUIREMENTS_TREE_COPY as treeCopy } from './requirements-tree.copy';
import { RequirementsStore } from './requirements.store';
import { failure, fakeRoute, listRow } from './requirements.testing';
import type { ApiError } from '../../../core/http/api-error';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';

provideLayoutTestStubs();

class TreeHarness extends ComponentHarness {
  static hostSelector = 'app-requirements-tree';
  readonly rows = this.locatorForAll('[role="treeitem"]');
  readonly outsideGroups = this.locatorForAll('[role="none"]');
  readonly windowNotice = this.locatorForOptional('[data-tree-window]');
  readonly loading = this.locatorForOptional('app-loading-pattern');
  readonly emptyState = this.locatorForOptional('app-empty-pattern');
  readonly errorState = this.locatorForOptional('app-error-pattern');
  readonly retry = this.locatorFor('app-error-pattern button');
  readonly reloadStale = this.locatorForOptional('[data-reload]');

  disclosure(id: string) {
    return this.locatorForOptional(`[data-disclosure="${id}"]`)();
  }

  row(id: string) {
    return this.locatorFor(`[data-requirement-id="${id}"]`)();
  }

  async ids(): Promise<(string | null)[]> {
    return Promise.all((await this.rows()).map((row) => row.getAttribute('data-requirement-id')));
  }

  async tabStops(): Promise<(string | null)[]> {
    const ids: (string | null)[] = [];
    for (const row of await this.rows()) {
      if ((await row.getAttribute('tabindex')) === '0') {
        ids.push(await row.getAttribute('data-requirement-id'));
      }
    }
    return ids;
  }

  /** Dispatches a keydown with the given `key` on the row, the same event the component reads. */
  async key(id: string, key: string): Promise<void> {
    await (await this.row(id)).dispatchEvent('keydown', { key });
  }
}

describe('RequirementsTreeComponent', () => {
  const route = {
    ...fakeRoute(),
    commands: vi.fn((...parts: string[]) => [
      '/orgs',
      'o1',
      'projects',
      'p1',
      'authoring',
      ...parts,
    ]),
  };
  const navigate = vi.fn().mockResolvedValue(true);
  const baseRows = [
    listRow('parent', { title: 'Parent' }),
    listRow('child', { title: 'Child', parent_requirement_id: 'parent' }),
    listRow('sibling', { title: 'Sibling' }),
    listRow('outside', { title: 'Outside child', parent_requirement_id: 'not-loaded' }),
  ];
  const rows = signal(baseRows);
  const flatRows = (count: number) =>
    Array.from({ length: count }, (_, index) => listRow('r' + index));
  const nested = [
    ...baseRows,
    listRow('grandchild', { title: 'Grandchild', parent_requirement_id: 'child' }),
  ];
  const expanded = signal<readonly string[]>(['parent']);
  const toggleExpanded = vi.fn((id: string) => {
    expanded.update((ids) =>
      ids.includes(id) ? ids.filter((value) => value !== id) : [...ids, id],
    );
  });
  const store = {
    treeRows: computed(() => flattenRequirements(rows(), new Set(expanded()))),
    rows,
    expanded,
    toggleExpanded,
    status: signal<'idle' | 'loading' | 'ready' | 'error'>('ready'),
    error: signal<ApiError | null>(null),
    reload: vi.fn(),
    readStale: signal(false),
    hasMore: signal(false),
    capped: signal(false),
    loadingMore: signal(false),
    moreError: signal(false),
    loadMore: vi.fn(),
  };

  beforeEach(() => {
    rows.set(baseRows);
    expanded.set(['parent']);
    store.status.set('ready');
    store.error.set(null);
    store.readStale.set(false);
    store.reload.mockClear();
    navigate.mockClear();
    route.commands.mockClear();
    toggleExpanded.mockClear();
    TestBed.configureTestingModule({
      imports: [RequirementsTreeComponent],
      providers: [
        provideZonelessChangeDetection(),
        { provide: RequirementsRoute, useValue: route },
        { provide: RequirementsStore, useValue: store },
        { provide: Router, useValue: { navigate } },
      ],
    });
  });
  afterEach(() => TestBed.resetTestingModule());

  async function mount(selectedId: string | null = null) {
    const fixture = TestBed.createComponent(RequirementsTreeComponent);
    fixture.componentRef.setInput('selectedId', selectedId);
    fixture.detectChanges();
    await fixture.whenStable();
    return TestbedHarnessEnvironment.harnessForFixture(fixture, TreeHarness);
  }

  it('renders the loaded hierarchy with semantic levels and expansion state', async () => {
    const tree = await mount('child');
    expect(await tree.ids()).toEqual(['parent', 'child', 'sibling', 'outside']);
    expect(await (await tree.row('parent')).text()).toContain('Parent');
    expect(await (await tree.row('parent')).getAttribute('aria-level')).toBe('1');
    expect(await (await tree.row('parent')).getAttribute('aria-expanded')).toBe('true');
    expect(await (await tree.row('child')).getAttribute('aria-level')).toBe('2');
    expect(await (await tree.row('child')).getAttribute('aria-selected')).toBe('true');
    expect(await (await tree.row('child')).getAttribute('aria-expanded')).toBeNull();
  });

  it('labels a parent-outside-window group and treats its child as a root', async () => {
    const tree = await mount();
    const groups = await tree.outsideGroups();
    expect(groups).toHaveLength(1);
    expect(await groups[0]?.text()).toBe(copy.tree.outsideGroup);
    expect(await (await tree.row('outside')).getAttribute('aria-level')).toBe('1');
    expect(await (await tree.row('outside')).text()).toContain('Outside child');
  });

  it('keeps one roving tab stop on the selected row', async () => {
    const tree = await mount('child');
    expect(await tree.tabStops()).toEqual(['child']);
    await (await tree.row('sibling')).focus();
    expect(await tree.tabStops()).toEqual(['sibling']);
  });

  it('falls back to the first loaded row when the selected row is outside the window', async () => {
    expect(await (await mount('not-loaded')).tabStops()).toEqual(['parent']);
  });

  it('moves with ArrowDown and ArrowUp without navigating or wrapping at the boundaries', async () => {
    const tree = await mount();
    await (await tree.row('parent')).focus();
    await tree.key('parent', 'ArrowDown');
    expect(await (await tree.row('child')).isFocused()).toBe(true);
    expect(await tree.tabStops()).toEqual(['child']);
    await tree.key('child', 'ArrowUp');
    expect(await (await tree.row('parent')).isFocused()).toBe(true);
    await tree.key('parent', 'ArrowUp');
    expect(await (await tree.row('parent')).isFocused()).toBe(true);
    await (await tree.row('outside')).focus();
    await tree.key('outside', 'ArrowDown');
    expect(await (await tree.row('outside')).isFocused()).toBe(true);
    expect(navigate).not.toHaveBeenCalled();
  });

  it('moves Home and End to the first and last visible tree rows', async () => {
    const tree = await mount();
    await tree.key('child', 'End');
    expect(await (await tree.row('outside')).isFocused()).toBe(true);
    await tree.key('outside', 'Home');
    expect(await (await tree.row('parent')).isFocused()).toBe(true);
    expect(await tree.tabStops()).toEqual(['parent']);
  });

  it('ArrowRight expands a collapsed parent then moves into its first child', async () => {
    expanded.set([]);
    const tree = await mount();
    expect(await tree.ids()).not.toContain('child');
    await (await tree.row('parent')).focus();
    await tree.key('parent', 'ArrowRight');
    expect(toggleExpanded).toHaveBeenCalledExactlyOnceWith('parent');
    expect(await (await tree.row('parent')).getAttribute('aria-expanded')).toBe('true');
    expect(await (await tree.row('parent')).isFocused()).toBe(true);
    await tree.key('parent', 'ArrowRight');
    expect(await (await tree.row('child')).isFocused()).toBe(true);
    await tree.key('child', 'ArrowRight');
    expect(await (await tree.row('child')).isFocused()).toBe(true);
  });

  it('ArrowLeft moves a leaf to its parent then collapses the parent', async () => {
    const tree = await mount();
    await tree.key('child', 'ArrowLeft');
    expect(await (await tree.row('parent')).isFocused()).toBe(true);
    expect(toggleExpanded).not.toHaveBeenCalled();
    await tree.key('parent', 'ArrowLeft');
    expect(toggleExpanded).toHaveBeenCalledExactlyOnceWith('parent');
    expect(await tree.ids()).toEqual(['parent', 'sibling', 'outside']);
    expect(await (await tree.row('parent')).getAttribute('aria-expanded')).toBe('false');
    expect(await tree.tabStops()).toEqual(['parent']);
  });

  it('Enter opens the focused requirement through the route without toggling expansion', async () => {
    const tree = await mount();
    await tree.key('child', 'Enter');
    expect(route.commands).toHaveBeenCalledExactlyOnceWith('requirements', 'child');
    expect(navigate).toHaveBeenCalledExactlyOnceWith([
      '/orgs',
      'o1',
      'projects',
      'p1',
      'authoring',
      'requirements',
      'child',
    ]);
    expect(toggleExpanded).not.toHaveBeenCalled();
  });

  it('toggles a branch from its chevron without opening the requirement', async () => {
    expanded.set([]);
    const tree = await mount();
    expect(await tree.disclosure('sibling')).toBeNull();
    await (await tree.disclosure('parent'))!.click();
    expect(await tree.ids()).toContain('child');
    await (await tree.disclosure('parent'))!.click();
    expect(await tree.ids()).not.toContain('child');
    expect(navigate).not.toHaveBeenCalled();
    await (await tree.row('sibling')).click();
    expect(route.commands).toHaveBeenCalledExactlyOnceWith('requirements', 'sibling');
  });

  it('expands every ancestor of a deep-linked requirement once, respecting a later collapse', async () => {
    rows.set(nested);
    expanded.set([]);
    const tree = await mount('grandchild');
    expect(await tree.ids()).toContain('grandchild');
    expect(await tree.tabStops()).toEqual(['grandchild']);
    await (await tree.disclosure('parent'))!.click();
    rows.set([...nested, listRow('later')]);
    expect(await tree.ids()).toContain('later');
    expect(await tree.ids()).not.toContain('child');
  });

  it('reveals a newly created child once its row arrives', async () => {
    expanded.set([]);
    const tree = await mount('created');
    rows.set([...baseRows, listRow('created', { parent_requirement_id: 'sibling' })]);
    expect(await tree.ids()).toContain('created');
    expect(await (await tree.row('sibling')).getAttribute('aria-expanded')).toBe('true');
  });

  it('mounts 200 rows without a notice and caps anything beyond that', async () => {
    rows.set(flatRows(200));
    const tree = await mount();
    expect(await tree.rows()).toHaveLength(200);
    expect(await tree.windowNotice()).toBeNull();
    rows.set(flatRows(450));
    expect(await tree.rows()).toHaveLength(200);
    expect(await (await tree.windowNotice())!.text()).toBe(treeCopy.windowed(1, 200, 450));
    await tree.key('r0', 'End');
    expect(await (await tree.row('r199')).isFocused()).toBe(true);
  });

  it('keeps the selected row inside the bounded window', async () => {
    rows.set(flatRows(450));
    const tree = await mount('r420');
    expect(await tree.rows()).toHaveLength(200);
    expect(await (await tree.windowNotice())!.text()).toBe(treeCopy.windowed(251, 450, 450));
    expect(await tree.tabStops()).toEqual(['r420']);
  });

  it('shows the loading state while the first page is read', async () => {
    rows.set([]);
    store.status.set('loading');
    const tree = await mount();
    expect(await tree.loading()).not.toBeNull();
    expect(await tree.emptyState()).toBeNull();
  });

  it('shows the empty state for a project without requirements', async () => {
    rows.set([]);
    const tree = await mount();
    expect(await (await tree.emptyState())!.text()).toContain(listCopy.empty);
    expect(await (await tree.emptyState())!.text()).toContain(listCopy.emptyDescriptionWrite);
    route.canWrite.set(false);
    expect(await (await tree.emptyState())!.text()).toContain(listCopy.emptyDescription);
    expect(await (await tree.emptyState())!.text()).not.toContain(listCopy.emptyDescriptionWrite);
    route.canWrite.set(true);
    expect(await tree.loading()).toBeNull();
  });

  it('shows a failed load with a retry that reads again', async () => {
    rows.set([]);
    store.status.set('error');
    store.error.set(failure().error);
    const tree = await mount();
    expect(await tree.errorState()).not.toBeNull();
    expect(await tree.emptyState()).toBeNull();
    await (await tree.retry()).click();
    expect(store.reload).toHaveBeenCalledOnce();
  });

  it('warns about a stale tree and reloads it, leaving focus on its tab stop', async () => {
    const tree = await mount('child');
    expect(await tree.reloadStale()).toBeNull();
    store.readStale.set(true);
    await (await tree.reloadStale())!.click();
    expect(store.reload).toHaveBeenCalledOnce();
    expect(await (await tree.row('child')).isFocused()).toBe(true);
  });
});
