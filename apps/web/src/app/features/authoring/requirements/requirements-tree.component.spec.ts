import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { REQUIREMENTS_EDITOR_COPY as copy } from './requirements-editor.copy';
import { flattenRequirements } from './requirements-hierarchy';
import { RequirementsRoute } from './requirements-route';
import { RequirementsTreeComponent } from './requirements-tree.component';
import { RequirementsStore } from './requirements.store';
import { fakeRoute, listRow } from './requirements.testing';
import { provideLayoutTestStubs } from '../../../shared/testing/layout.testing';

provideLayoutTestStubs();

class TreeHarness extends ComponentHarness {
  static hostSelector = 'app-requirements-tree';
  readonly rows = this.locatorForAll('[role="treeitem"]');
  readonly outsideGroups = this.locatorForAll('[role="none"]');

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
  const rows = signal([
    listRow('parent', { title: 'Parent' }),
    listRow('child', { title: 'Child', parent_requirement_id: 'parent' }),
    listRow('sibling', { title: 'Sibling' }),
    listRow('outside', { title: 'Outside child', parent_requirement_id: 'not-loaded' }),
  ]);
  const expanded = signal<readonly string[]>(['parent']);
  const toggleExpanded = vi.fn((id: string) => {
    expanded.update((ids) =>
      ids.includes(id) ? ids.filter((value) => value !== id) : [...ids, id],
    );
  });
  const store = {
    treeRows: computed(() => flattenRequirements(rows(), new Set(expanded()))),
    expanded,
    toggleExpanded,
    hasMore: signal(false),
    capped: signal(false),
    loadingMore: signal(false),
    moreError: signal(false),
    loadMore: vi.fn(),
  };

  beforeEach(() => {
    expanded.set(['parent']);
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
});
