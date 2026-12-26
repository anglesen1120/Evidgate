import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, NO_ERRORS_SCHEMA, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { SessionStore } from '../../../core/session/session.store';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { RequirementCoverageComponent } from './requirement-coverage.component';
import { RequirementCoverageStore } from './requirement-coverage.store';
import { RequirementEditorComponent } from './requirement-editor.component';
import { RequirementEditorStore } from './requirement-editor.store';
import { RequirementHistoryComponent } from './requirement-history.component';
import { RequirementHistoryStore } from './requirement-history.store';
import { RequirementLinksComponent } from './requirement-links.component';
import { RequirementsListComponent } from './requirements-list.component';
import { RequirementsPage } from './requirements.page';
import { RequirementsRoute } from './requirements-route';
import { RequirementsTreeComponent } from './requirements-tree.component';
import type { RequirementBrowseView } from './requirements.model';
import { RequirementsStore } from './requirements.store';
import { fakeRoute, headOf } from './requirements.testing';

class PageHarness extends ComponentHarness {
  static hostSelector = 'app-requirements-page';
  readonly addChild = this.locatorForOptional('[data-add-child]');
  readonly importLink = this.locatorForOptional('a[href*="import-export"]');
  readonly newLink = this.locatorForOptional('header a[href$="/requirements/new"]');
  readonly notes = this.locatorForAll('app-inline-feedback');
  readonly desktopNotices = this.locatorForAll('app-desktop-required-notice [role="note"]');
  readonly titles = this.locatorForAll('app-section-header[data-selected-title] h2');
  readonly sectionLinks = this.locatorForAll('nav a');
}

async function setup(permissions: readonly string[] = []) {
  const route = {
    ...fakeRoute(),
    commands: (...parts: string[]) => ['/orgs', 'o1', 'projects', 'p1', 'authoring', ...parts],
  };
  const desktop = signal(true);
  const base = signal<ReturnType<typeof headOf> | undefined>(headOf({ title: 'Checkout' }));
  const removed = signal(false);
  const view = signal<RequirementBrowseView>('list');
  const requirements = { view, setView: (next: RequirementBrowseView) => view.set(next) };
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([]),
      {
        provide: SessionStore,
        useValue: { has: (permission: string) => permissions.includes(permission) },
      },
      {
        provide: NarrowMutationPolicy,
        useValue: { canMutate: desktop, narrow: computed(() => !desktop()) },
      },
    ],
  });
  TestBed.overrideComponent(RequirementsPage, {
    remove: {
      imports: [
        RequirementsListComponent,
        RequirementsTreeComponent,
        RequirementEditorComponent,
        RequirementHistoryComponent,
        RequirementLinksComponent,
        RequirementCoverageComponent,
      ],
    },
    add: { schemas: [NO_ERRORS_SCHEMA] },
  });
  TestBed.overrideComponent(RequirementsPage, {
    set: {
      providers: [
        { provide: RequirementsRoute, useValue: route },
        { provide: RequirementsStore, useValue: requirements },
        { provide: RequirementEditorStore, useValue: { base, removed } },
        { provide: RequirementHistoryStore, useValue: {} },
        { provide: RequirementCoverageStore, useValue: {} },
      ],
    },
  });
  const fixture = TestBed.createComponent(RequirementsPage);
  const page = await TestbedHarnessEnvironment.harnessForFixture(fixture, PageHarness);
  await fixture.whenStable();
  const host = fixture.nativeElement as HTMLElement;
  const find = (selector: string) => host.querySelector<HTMLElement>(selector);
  return { route, desktop, base, removed, page, fixture, find };
}

describe('RequirementsPage', () => {
  it('links the four authoring sections in the link token and marks Requirements current', async () => {
    const { page } = await setup();
    const links = await page.sectionLinks();

    expect(await Promise.all(links.map((link) => link.getAttribute('href')))).toEqual([
      '/orgs/o1/projects/p1/authoring',
      '/orgs/o1/projects/p1/authoring/requirements',
      '/orgs/o1/projects/p1/authoring/reports',
      '/orgs/o1/projects/p1/authoring/manual-runs',
    ]);
    expect(await Promise.all(links.map((link) => link.getAttribute('aria-current')))).toEqual([
      null,
      'page',
      null,
      null,
    ]);
    for (const link of links) expect(await link.hasClass('text-primary')).toBe(true);
  });

  it('offers import with a way back and a child of the selected requirement to a writer', async () => {
    const { page } = await setup();
    expect(await (await page.importLink())!.getAttribute('href')).toContain(
      'returnTo=requirements',
    );
    expect(await (await page.addChild())!.getAttribute('href')).toBe(
      '/orgs/o1/projects/p1/authoring/requirements/new?parent=r1',
    );
  });

  it('shows a read-only user one notice and no import, create or add-child action', async () => {
    const { route, page } = await setup();
    route.canWrite.set(false);
    expect(await page.importLink()).toBeNull();
    expect(await page.newLink()).toBeNull();
    expect(await page.addChild()).toBeNull();
    const notes = await page.notes();
    expect(notes).toHaveLength(1);
    expect(await notes[0]!.text()).toContain('Read only');
  });

  it('offers a manual run of the selected requirement only to a role that may run one', async () => {
    const reader = await setup();
    expect(reader.find('[data-start-run]')).toBeNull();
    TestBed.resetTestingModule();

    const { find } = await setup(['manual_run:write']);

    expect(find('[data-start-run]')?.getAttribute('href')).toBe(
      '/orgs/o1/projects/p1/authoring/manual-runs/new?requirement_id=r1',
    );
  });

  it('links the selected requirement to generation only for a role that may generate', async () => {
    const reader = await setup();
    expect(reader.find('[data-generate]')).toBeNull();
    TestBed.resetTestingModule();

    const { find, removed, fixture } = await setup(['authoring:generate']);

    expect(find('[data-generate]')?.getAttribute('href')).toBe(
      '/orgs/o1/projects/p1/generation?requirement=r1',
    );
    removed.set(true);
    await fixture.whenStable();
    expect(find('[data-generate]')).toBeNull();
  });

  it('hides add child for a removed or unloaded requirement', async () => {
    const { base, removed, page } = await setup();
    removed.set(true);
    expect(await page.addChild()).toBeNull();
    removed.set(false);
    base.set(undefined);
    expect(await page.addChild()).toBeNull();
  });

  it('replaces mutation actions with one desktop notice on a narrow screen', async () => {
    const { desktop, page } = await setup();
    expect(await page.desktopNotices()).toHaveLength(0);
    desktop.set(false);
    expect(await page.desktopNotices()).toHaveLength(1);
    expect(await page.addChild()).toBeNull();
    expect(await page.newLink()).toBeNull();
  });

  it('leaves the title heading to the editor panel and heads the other panels', async () => {
    const { route, page } = await setup();
    expect(await page.titles()).toHaveLength(0);
    route.panel.set('history');
    const titles = await page.titles();
    expect(titles).toHaveLength(1);
    expect(await titles[0]!.text()).toBe('Checkout');
  });

  it('browses one view at a time, so the list and the tree never both report a state', async () => {
    const { route, fixture, find } = await setup();
    route.mode.set('browse');
    route.requirementId.set(null);
    await fixture.whenStable();
    expect(find('app-requirements-list')).not.toBeNull();
    expect(find('app-requirements-tree')).toBeNull();
    expect(find('[data-view="list"]')?.getAttribute('aria-pressed')).toBe('true');

    find('[data-view="tree"]')?.click();
    await fixture.whenStable();
    expect(find('app-requirements-tree')).not.toBeNull();
    expect(find('app-requirements-list')).toBeNull();
    expect(find('[data-view="tree"]')?.getAttribute('aria-pressed')).toBe('true');
    expect(find('[data-browse-toggle]')).toBeNull();
  });

  it('discloses the hierarchy of a selected requirement and closes it on Escape', async () => {
    const { fixture, find } = await setup();
    const toggle = find('[data-browse-toggle]');
    const tree = find('#requirements-hierarchy');
    expect(toggle?.textContent.trim()).toBe('Browse requirements');
    expect(toggle?.getAttribute('aria-expanded')).toBe('false');
    expect(tree?.classList.contains('max-xl:hidden')).toBe(true);

    toggle?.click();
    await fixture.whenStable();
    expect(toggle?.getAttribute('aria-expanded')).toBe('true');
    expect(tree?.classList.contains('max-xl:hidden')).toBe(false);

    tree?.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await fixture.whenStable();
    expect(toggle?.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(toggle);
  });

  it('closes the disclosure on a new selection and takes focus off the hidden tree', async () => {
    const { route, fixture, find } = await setup();
    find('[data-browse-toggle]')?.click();
    await fixture.whenStable();
    const row = find('app-requirements-tree');
    row?.setAttribute('tabindex', '-1');
    row?.focus();

    route.requirementId.set('r2');
    await fixture.whenStable();
    const toggle = find('[data-browse-toggle]');
    expect(toggle?.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(toggle);
  });

  it('shows the shared forbidden pattern and no requirement surface without read access', async () => {
    const { route, fixture, find } = await setup();
    route.canRead.set(false);
    await fixture.whenStable();
    expect(find('app-forbidden-pattern')).not.toBeNull();
    expect(find('app-requirements-tree')).toBeNull();
    expect(find('app-requirements-list')).toBeNull();
  });
});
