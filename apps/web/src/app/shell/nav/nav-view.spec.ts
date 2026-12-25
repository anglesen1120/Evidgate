// 09.1.1-T4.1 (plan 09.1.1 §10 T4.1, §5; CR-D-2 navigation rule; D-S68-Q1/Q4): the sidebar view.
// The spec runs the real `SessionStore` against fake identity reads, so it proves the three filters
// together — phase, server-declared permission and scope — and the URLs the items carry, rather
// than restating the registry.
//
// The permission set is built from the registry's own codes, so a new entry cannot be added without
// this suite exercising it.

import { TestBed } from '@angular/core/testing';
import type { OrganizationSummaryDto, ProjectDto } from '@evidgate/sdk';

import { IdentityDataService } from '../../core/data/identity-data.service';
import { EffectivePermissionsSource } from '../../core/session/effective-permissions.source';
import { SessionStore } from '../../core/session/session.store';
import type { NavGroupView } from './nav.models';
import { NAV_ENTRIES } from './nav-registry';
import { isEntryActive } from './product-phase';
import { NavViewService, navEntryLink } from './nav-view';

const ORG: OrganizationSummaryDto = {
  id: 'o-1',
  slug: 'acme-robotics',
  name: 'Acme Robotics',
  status: 'active',
};
const OTHER_ORG: OrganizationSummaryDto = {
  id: 'o-2',
  slug: 'lumen-labs',
  name: 'Lumen Labs',
  status: 'active',
};

function project(id: string, orgId: string): ProjectDto {
  return {
    id,
    org_id: orgId,
    name: `Project ${id}`,
    slug: `project-${id}`,
    status: 'active',
    default_environment_id: null,
    created_at: '2026-10-02T09:00:00Z',
    updated_at: '2026-10-18T11:20:00Z',
    version: 1,
    retention_days: null,
    monthly_run_quota: null,
    case_prefix: 'PROJ',
  };
}

const PROJECT = project('p-1', 'o-1');

/** Every code the registry can gate on — the whole sidebar's grant set. */
const ALL_CODES: ReadonlySet<string> = new Set(NAV_ENTRIES.map((entry) => entry.permission));

class FakeIdentityDataService {
  organizations: readonly OrganizationSummaryDto[] = [ORG, OTHER_ORG];
  projectsByOrg = new Map<string, readonly ProjectDto[]>([['o-1', [PROJECT]]]);

  listMyOrganizations(): Promise<readonly OrganizationSummaryDto[]> {
    return Promise.resolve(this.organizations);
  }

  listProjects(orgId: string): Promise<readonly ProjectDto[]> {
    return Promise.resolve(this.projectsByOrg.get(orgId) ?? []);
  }

  listPermissions(): Promise<never> {
    throw new Error('the nav view must not read the catalogue directly');
  }
}

class FakePermissionsSource {
  granted: ReadonlySet<string> = ALL_CODES;

  load(): Promise<ReadonlySet<string>> {
    return Promise.resolve(this.granted);
  }
}

/** The ids of one group's items, in render order. */
function idsOf(groups: readonly NavGroupView[], groupId: string): string[] {
  return groups.find((group) => group.id === groupId)?.items.map((item) => item.id) ?? [];
}

/** The link of one item, or `undefined` when it is not rendered. */
function linkOf(view: NavViewService, entryId: string): readonly string[] | undefined {
  for (const group of view.groups()) {
    const item = group.items.find((candidate) => candidate.id === entryId);
    if (item !== undefined) {
      return item.link;
    }
  }
  return undefined;
}

describe('NavViewService (09.1.1-T4.1)', () => {
  let identity: FakeIdentityDataService;
  let source: FakePermissionsSource;
  let session: SessionStore;
  let view: NavViewService;

  beforeEach(() => {
    identity = new FakeIdentityDataService();
    source = new FakePermissionsSource();
    TestBed.configureTestingModule({
      providers: [
        { provide: IdentityDataService, useValue: identity },
        { provide: EffectivePermissionsSource, useValue: source },
      ],
    });
    session = TestBed.inject(SessionStore);
    view = TestBed.inject(NavViewService);
  });

  async function authenticatedWithProject(): Promise<void> {
    await session.bootstrap();
    await session.resolveScope(ORG.id, PROJECT.id);
  }

  it('renders nothing before an org is resolved', async () => {
    await session.bootstrap();

    expect(view.groups()).toEqual([]);
    expect(view.sidebarGroups()).toEqual([]);
    expect(view.settings()).toBeNull();
    expect(view.destinations()).toEqual([]);
  });

  it('renders nothing for an empty permission set', async () => {
    source.granted = new Set<string>();
    await authenticatedWithProject();

    expect(view.groups()).toEqual([]);
    expect(view.settings()).toBeNull();
    expect(view.destinations()).toEqual([]);
  });

  it('renders only the G1 entries, in the groups that hold them', async () => {
    await authenticatedWithProject();

    expect(view.groups().map((group) => group.id)).toEqual([
      'workspace',
      'authoring',
      'administration',
    ]);
    expect(idsOf(view.groups(), 'workspace')).toEqual(['org-overview', 'overview', 'onboarding']);
    expect(idsOf(view.groups(), 'authoring')).toEqual([
      'authoring',
      'pending-changes',
      'generation',
      'trackers',
    ]);
    expect(idsOf(view.groups(), 'administration')).toEqual([
      'members',
      'settings',
      'quota',
      'audit',
      'ai-settings',
    ]);
    expect(view.sidebarGroups().map((group) => group.id)).toEqual(['workspace', 'authoring']);
    expect(view.settings()?.link).toEqual(['/orgs', ORG.id, 'settings']);
    expect(view.destinations().find((entry) => entry.id === 'audit')?.groupLabel).toBe(
      'Billing & Audit',
    );
  });

  it('lists the usage page in the strip beside its tab, only while usage:read admits it', async () => {
    await authenticatedWithProject();
    const billing = () =>
      view
        .settingsSections()
        .find((section) => section.id === 'billing')
        ?.items.map((item) => ({ id: item.id, link: item.link }));

    expect(billing()).toEqual([
      { id: 'quota-retention', link: ['/orgs', ORG.id, 'settings', 'quota-retention'] },
      { id: 'audit', link: ['/orgs', ORG.id, 'settings', 'audit'] },
      { id: 'quota', link: ['/orgs', ORG.id, 'usage'] },
    ]);
  });

  it('leaves the usage page out of the strip without usage:read', async () => {
    source.granted = new Set(['organization:read', 'audit:read']);
    await authenticatedWithProject();

    const ids = view.settingsSections().flatMap((section) => section.items.map((item) => item.id));
    expect(ids).toEqual(['audit']);
  });

  it('falls back to standalone Members without the Settings index permission', async () => {
    source.granted = new Set(['membership:read']);
    await authenticatedWithProject();

    expect(view.settings()?.link).toEqual(['/orgs', ORG.id, 'members']);
    expect(linkOf(view, 'members')).toEqual(['/orgs', ORG.id, 'members']);
  });

  it('prefers the reachable standalone destination over an index with no available child', async () => {
    source.granted = new Set(['organization:read', 'authoring:read']);
    await authenticatedWithProject();
    expect(view.settings()?.link).toEqual(['/orgs', ORG.id, 'projects', PROJECT.id, 'ai-settings']);
    await session.resolveScope(ORG.id, null);
    expect(view.settings()?.link).toEqual(['/orgs', ORG.id, 'settings']);
  });

  it('hides a later-phase entry even when its permission is granted', async () => {
    await authenticatedWithProject();

    const laterPhase = ['runs', 'scripts', 'catalog', 'mapping', 'secrets', 'security', 'support'];
    for (const id of laterPhase) {
      expect(linkOf(view, id)).toBeUndefined();
    }
    expect(view.groups().map((group) => group.id)).not.toContain('quality');
    expect(view.groups().map((group) => group.id)).not.toContain('healing');
  });

  it('hides an entry whose permission the set lacks', async () => {
    source.granted = new Set([...ALL_CODES].filter((code) => code !== 'authoring:write'));
    await authenticatedWithProject();

    expect(linkOf(view, 'pending-changes')).toBeUndefined();
    expect(idsOf(view.groups(), 'authoring')).toEqual(['authoring', 'generation', 'trackers']);
  });

  it('drops a whole group when none of its entries survive', async () => {
    // One design-only code that gates no settings entry.
    source.granted = new Set(['authoring:generate']);
    await authenticatedWithProject();

    expect(view.groups().map((group) => group.id)).toEqual(['authoring']);
    expect(idsOf(view.groups(), 'authoring')).toEqual(['generation']);
  });

  it('gates the AI settings entry on authoring:read, not project:read', async () => {
    source.granted = new Set(['project:read']);
    await authenticatedWithProject();
    expect(linkOf(view, 'ai-settings')).toBeUndefined();
    expect(linkOf(view, 'overview')).toBeDefined();
  });

  it('shows the AI settings entry to a holder of authoring:read', async () => {
    source.granted = new Set(['authoring:read']);
    await authenticatedWithProject();

    expect(linkOf(view, 'ai-settings')).toBeDefined();
  });

  it('needs a project for a project-scope entry and only an org for an org-scope one', async () => {
    await session.bootstrap();
    await session.resolveScope(ORG.id, null);

    expect(idsOf(view.groups(), 'workspace')).toEqual(['org-overview', 'onboarding']);
    expect(idsOf(view.groups(), 'administration')).toEqual([
      'members',
      'settings',
      'quota',
      'audit',
    ]);
    expect(linkOf(view, 'ai-settings')).toBeUndefined();
  });

  it('links an org-scope entry under the org and a project-scope entry under its project', async () => {
    await authenticatedWithProject();

    expect(linkOf(view, 'org-overview')).toEqual(['/orgs', 'o-1', 'overview']);
    expect(linkOf(view, 'onboarding')).toEqual(['/orgs', 'o-1', 'onboarding']);
    expect(linkOf(view, 'authoring')).toEqual(['/orgs', 'o-1', 'projects', 'p-1', 'authoring']);
    expect(linkOf(view, 'settings')).toEqual(['/orgs', 'o-1', 'settings']);
    expect(linkOf(view, 'ai-settings')).toEqual(['/orgs', 'o-1', 'projects', 'p-1', 'ai-settings']);
  });

  it('links the moved mapping entry to the built catalog/mappings screen', () => {
    const mapping = NAV_ENTRIES.find((entry) => entry.id === 'mapping');
    expect(mapping?.segment).toBe('catalog/mappings');
    expect(navEntryLink(mapping!, ORG.id, PROJECT.id)).toEqual([
      '/orgs',
      ORG.id,
      'projects',
      PROJECT.id,
      'catalog',
      'mappings',
    ]);
    expect(navEntryLink(mapping!, ORG.id, null)).toBeNull();
  });

  it('builds every entry link from its scope and registry segment, all entries and both scopes', async () => {
    await authenticatedWithProject();

    for (const entry of NAV_ENTRIES) {
      const path = entry.segment.split('/');
      const expected =
        entry.scope === 'org'
          ? ['/orgs', ORG.id, ...path]
          : ['/orgs', ORG.id, 'projects', PROJECT.id, ...path];
      expect(navEntryLink(entry, ORG.id, PROJECT.id), entry.id).toEqual(expected);
      expect(linkOf(view, entry.id) ?? null, entry.id).toEqual(
        isEntryActive(entry) ? expected : null,
      );
    }
  });

  it('offers the organization usage shortcut to a usage reader without Settings access', async () => {
    source.granted = new Set(['usage:read']);
    await session.bootstrap();
    await session.resolveScope(ORG.id, null);

    expect(linkOf(view, 'quota')).toEqual(['/orgs', 'o-1', 'usage']);
    expect(linkOf(view, 'settings')).toBeUndefined();
  });

  it('projects a separate short label without replacing the complete accessible label', async () => {
    await authenticatedWithProject();
    const quota = view
      .groups()
      .flatMap((group) => group.items)
      .find((item) => item.id === 'quota');
    const registryRow = NAV_ENTRIES.find((entry) => entry.id === 'quota');
    expect(quota?.label).toBe(registryRow?.label);
    expect(quota?.shortLabel).toBe('AI credits');
    expect(quota?.shortLabel).toBe(registryRow?.shortLabel);
    expect(quota?.link).toEqual(['/orgs', 'o-1', 'usage']);
  });

  it('renders the labels and icons the registry declares', async () => {
    await authenticatedWithProject();

    const authoring = view
      .groups()
      .flatMap((group) => group.items)
      .find((item) => item.id === 'authoring');
    const registryRow = NAV_ENTRIES.find((entry) => entry.id === 'authoring');

    expect(authoring?.label).toBe(registryRow?.label);
    expect(authoring?.icon).toBe(registryRow?.icon);
    expect(view.groups()[0]?.label).toBe('Workspace');
  });

  it('recomputes when the resolved project changes', async () => {
    // Both projects are listed before the scope resolves, so the case holds whether the store
    // answers a same-org switch from its cache or re-reads the list.
    identity.projectsByOrg.set('o-1', [PROJECT, project('p-2', 'o-1')]);
    await authenticatedWithProject();
    expect(linkOf(view, 'authoring')).toEqual(['/orgs', 'o-1', 'projects', 'p-1', 'authoring']);

    await session.resolveScope(ORG.id, 'p-2');

    expect(linkOf(view, 'authoring')).toEqual(['/orgs', 'o-1', 'projects', 'p-2', 'authoring']);
  });

  it('recomputes to nothing when the scope is refused', async () => {
    await authenticatedWithProject();

    await session.resolveScope('o-foreign', null);

    expect(view.groups()).toEqual([]);
  });
});
