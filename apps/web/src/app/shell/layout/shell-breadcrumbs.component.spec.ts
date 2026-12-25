import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { SessionStore } from '../../core/session/session.store';
import { NAV_ENTRIES } from '../nav/nav-registry';
import { NavViewService, navEntryLink } from '../nav/nav-view';
import { NotFoundPage } from '../pages/not-found.page';
import { RunBreadcrumbItem } from './shell-breadcrumbs.run-item';
import { ShellBreadcrumbsComponent } from './shell-breadcrumbs.component';

class Breadcrumbs extends ComponentHarness {
  static hostSelector = 'app-shell-breadcrumbs';
  readonly names = this.locatorForAll('li bdi');
  readonly current = this.locatorForOptional('[aria-current="page"]');
}

describe('Shell breadcrumbs', () => {
  async function open(path: string, grants: string[]) {
    const granted = signal(new Set(grants));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          {
            path: 'orgs/o/settings/members',
            component: NotFoundPage,
            data: { settingsTabId: 'members' },
          },
          {
            path: 'orgs/:orgId/projects/:projectId/runs/:runId',
            component: NotFoundPage,
            data: { runBreadcrumb: true },
          },
          { path: '**', component: NotFoundPage },
        ]),
        {
          provide: SessionStore,
          useValue: {
            currentOrg: signal({ id: 'o', name: 'Acme' }),
            currentProject: signal({ id: 'p', name: 'Storefront' }),
            has: (code: string) => granted().has(code),
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(ShellBreadcrumbsComponent);
    await TestBed.inject(Router).navigateByUrl('/orgs/o/projects/p/' + path);
    const crumbs = await TestbedHarnessEnvironment.harnessForFixture(fixture, Breadcrumbs);
    return { crumbs, granted };
  }

  it('shows only an admitted run as the current short item after Runs', async () => {
    const id = '018f0000-0000-7000-8000-000000000fa1';
    const { crumbs } = await open(`runs/${id}`, []);
    const names = () =>
      crumbs.names().then((parts) => Promise.all(parts.map((part) => part.text())));
    expect(await names()).toEqual(['Acme', 'Storefront', 'Runs']);
    expect(await crumbs.current()).toBeNull();
    TestBed.inject(RunBreadcrumbItem).id.set(id);
    expect(await names()).toEqual(['Acme', 'Storefront', 'Runs', '018f0…00fa1']);
    expect(await (await crumbs.current())?.text()).toBe('018f0…00fa1');
    await TestBed.inject(Router).navigateByUrl('/orgs/o/projects/p/runs/unknown');
    expect(await names()).toEqual(['Acme', 'Storefront', 'Runs']);
  });

  it('uses the registered parent and detail label, never the raw case id or query', async () => {
    const { crumbs } = await open('authoring/cases/record-id?from=list', ['authoring:read']);
    expect(await Promise.all((await crumbs.names()).map((name) => name.text()))).toEqual([
      'Acme',
      'Storefront',
      'Feature tree',
      'Test case editor',
    ]);
    expect(await (await crumbs.current())?.text()).toBe('Test case editor');
  });

  it('names the admitted settings tab even when its standalone entry is not listed', async () => {
    const { crumbs } = await open('overview', ['organization:read']);
    await TestBed.inject(Router).navigateByUrl('/orgs/o/settings/members');
    expect(await (await crumbs.current())?.text()).toBe('Members');
  });

  it('does not disclose an unavailable contextual parent', async () => {
    const { crumbs, granted } = await open('ai-settings', ['authoring:read', 'organization:read']);
    const labels = async () => Promise.all((await crumbs.names()).map((name) => name.text()));
    expect(await labels()).toEqual(['Acme', 'Storefront', 'Settings', 'Project AI settings']);
    granted.set(new Set(['authoring:read']));
    expect(await labels()).toEqual(['Acme', 'Storefront', 'Project AI settings']);
  });

  it('names every registry entry once under its parent, preferring the nested mapping entry', async () => {
    const entries = NAV_ENTRIES;
    const items = entries.map((entry) => ({
      id: entry.id,
      label: entry.label,
      icon: entry.icon,
      parentId: entry.parentId,
      link: navEntryLink(entry, 'o', 'p') ?? [],
    }));
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: '**', component: NotFoundPage }]),
        {
          provide: SessionStore,
          useValue: {
            currentOrg: signal({ id: 'o', name: 'Acme' }),
            currentProject: signal({ id: 'p', name: 'Storefront' }),
            has: () => true,
          },
        },
        {
          provide: NavViewService,
          useValue: {
            groups: signal([{ id: 'workspace', label: 'Workspace', items }]),
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(ShellBreadcrumbsComponent);
    const router = TestBed.inject(Router);
    const crumbs = await TestbedHarnessEnvironment.harnessForFixture(fixture, Breadcrumbs);
    const names = () =>
      crumbs.names().then((parts) => Promise.all(parts.map((part) => part.text())));
    for (const entry of entries) {
      const link = navEntryLink(entry, 'o', 'p');
      if (link === null) throw new Error(`no ${entry.id} link`);
      await router.navigateByUrl(link.join('/'));
      const parent = entries.find((candidate) => candidate.id === entry.parentId);
      const expected = [
        'Acme',
        'Storefront',
        ...(parent === undefined ? [] : [parent.label]),
        entry.label,
      ];
      expect(await names(), entry.id).toEqual(expected);
      expect(
        (await names()).filter((name) => name === entry.label),
        entry.id,
      ).toHaveLength(1);
    }
    const catalog = entries.find((entry) => entry.id === 'catalog')!;
    const mapping = entries.find((entry) => entry.id === 'mapping')!;
    const mappingLink = navEntryLink(mapping, 'o', 'p');
    if (mappingLink === null) throw new Error('no mapping link');
    await router.navigateByUrl(mappingLink.join('/'));
    const mappingNames = await names();
    const mappingParent = entries.find((entry) => entry.id === mapping.parentId)?.label;
    expect(mappingNames).toEqual(
      ['Acme', 'Storefront', mappingParent, mapping.label].filter(
        (name): name is string => name !== undefined,
      ),
    );
    expect(mappingNames).not.toContain(catalog.label);
  });
});
