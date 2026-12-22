import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { computed, NO_ERRORS_SCHEMA, provideZonelessChangeDetection, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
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

async function setup() {
  const route = {
    ...fakeRoute(),
    commands: (...parts: string[]) => ['/orgs', 'o1', 'projects', 'p1', 'authoring', ...parts],
  };
  const desktop = signal(true);
  const base = signal<ReturnType<typeof headOf> | undefined>(headOf({ title: 'Checkout' }));
  const removed = signal(false);
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([]),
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
        { provide: RequirementEditorStore, useValue: { base, removed } },
        { provide: RequirementHistoryStore, useValue: {} },
        { provide: RequirementCoverageStore, useValue: {} },
      ],
    },
  });
  const fixture = TestBed.createComponent(RequirementsPage);
  const page = await TestbedHarnessEnvironment.harnessForFixture(fixture, PageHarness);
  return { route, desktop, base, removed, page };
}

describe('RequirementsPage', () => {
  it('links the three authoring sections in the link token and marks Requirements current', async () => {
    const { page } = await setup();
    const links = await page.sectionLinks();

    expect(await Promise.all(links.map((link) => link.getAttribute('href')))).toEqual([
      '/orgs/o1/projects/p1/authoring',
      '/orgs/o1/projects/p1/authoring/requirements',
      '/orgs/o1/projects/p1/authoring/reports',
    ]);
    expect(await Promise.all(links.map((link) => link.getAttribute('aria-current')))).toEqual([
      null,
      'page',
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
});
