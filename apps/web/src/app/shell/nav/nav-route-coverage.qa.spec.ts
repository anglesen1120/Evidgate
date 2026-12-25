import {
  LEGACY_ORG_ENTRY_ROUTES,
  LEGACY_PROJECT_ENTRY_ROUTES,
  ORG_SCOPE_ENTRY_ROUTES,
  PROJECT_SCOPE_ENTRY_ROUTES,
  routes,
} from '../../app.routes';
import { NAV_ENTRIES } from './nav-registry';

describe('Navigation registry product route coverage', () => {
  it('mounts both entry collections and legacy redirects under their declared scopes', () => {
    expect(NAV_ENTRIES.length).toBeGreaterThanOrEqual(30);
    const shell = routes.find((route) => route.path === '' && route.loadComponent !== undefined);
    const organization = shell?.children?.find((route) => route.path === 'orgs/:orgId');
    const project = organization?.children?.find((route) => route.path === 'projects/:projectId');
    expect(organization).toBeDefined();
    expect(project).toBeDefined();
    for (const route of ORG_SCOPE_ENTRY_ROUTES) expect(organization?.children).toContain(route);
    for (const route of PROJECT_SCOPE_ENTRY_ROUTES) expect(project?.children).toContain(route);
    for (const route of LEGACY_ORG_ENTRY_ROUTES) expect(organization?.children).toContain(route);
    for (const route of LEGACY_PROJECT_ENTRY_ROUTES) expect(project?.children).toContain(route);
  });

  it.each(NAV_ENTRIES)(
    'maps $id to one guarded route registration with its exact segment and scope',
    (entry) => {
      const owningRoutes =
        entry.scope === 'org' ? ORG_SCOPE_ENTRY_ROUTES : PROJECT_SCOPE_ENTRY_ROUTES;
      const matches = owningRoutes.filter((route) => route.data?.['entryId'] === entry.id);
      if (entry.segment.includes('/')) {
        expect(matches).toHaveLength(0);
        const ownerPath = entry.segment.split('/')[0];
        const owner = owningRoutes.find((route) => route.path === ownerPath);
        expect(owner?.canMatch).toHaveLength(2);
        expect(typeof (owner?.loadComponent ?? owner?.loadChildren)).toBe('function');
      } else {
        expect(matches).toHaveLength(1);
        const route = matches[0];
        expect(route?.path).toBe(entry.segment);
        expect(route?.canMatch).toHaveLength(2);
        expect(typeof (route?.loadComponent ?? route?.loadChildren)).toBe('function');
      }
      const otherRoutes =
        entry.scope === 'org' ? PROJECT_SCOPE_ENTRY_ROUTES : ORG_SCOPE_ENTRY_ROUTES;
      expect(otherRoutes.some((candidate) => candidate.data?.['entryId'] === entry.id)).toBe(false);

      const legacyRoutes =
        entry.scope === 'org' ? LEGACY_ORG_ENTRY_ROUTES : LEGACY_PROJECT_ENTRY_ROUTES;
      const legacy = legacyRoutes.filter((route) => route.data?.['legacyEntryId'] === entry.id);
      if (entry.legacySegment === undefined) {
        expect(legacy).toHaveLength(0);
      } else {
        expect(legacy).toHaveLength(1);
        expect(legacy[0]?.path).toBe(entry.legacySegment);
        expect(legacy[0]?.canMatch).toHaveLength(2);
        expect(legacy[0]?.canActivate).toHaveLength(1);
      }
    },
  );
});
