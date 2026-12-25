// 09.1.1-T4.1 (plan 09.1.1 §10 T4, §4 "routes delivered"; 00 §5.6 W1/W7, 00 §9.2; D-S68-Q1..Q4): the
// route table of the app. It is generated from `NAV_ENTRIES`, so a sidebar entry and its route can
// never disagree: the segment, the phase and the permission all come from the registry row, and
// the row's `area` picks the lazy chunk. Nothing here repeats a segment or a permission string.
//
// Shape (Q4 — the URL mirrors the API paths):
//
//   /login, /auth/callback                  → sign-in flow, outside the shell (09.1.1-T5)
//   /sign-in/magic, /invite                 → mailed links, outside the shell, no guard
//   /orgs/:orgId                            → shell; org scope guards
//   /orgs/:orgId/<segment>                  → one org-scope entry
//   /orgs/:orgId/projects/:projectId        → project scope guards; '' redirects to `overview`
//   /orgs/:orgId/projects/:projectId/<segment> → one project-scope entry
//   /forbidden /welcome /unavailable → shell-local pattern pages (T8 owns the real patterns)
//   **                                      → not found
//
// Guard refusal semantics — the client gate is a convenience, the API's 403/404 stay authoritative:
//   - a foreign or unknown org/project id makes the scope guard return `false`, so the route is not
//     matched and the wildcard renders the same not-found page an unknown path renders. It is never
//     a 403: a 403 would confirm that the id exists in some other tenant (00 §9.2).
//   - a missing permission on a route that does exist redirects to `/forbidden` (UrlTree).
//   - an anonymous session redirects to `/login?returnUrl=<url>`.
//   - a phase-later entry (Q: G2+ in the G1 build) does not match at all, so it is a 404 like any
//     other unknown path — hidden, never teased.
//
// A direct page or a feature-specific table takes precedence over the area's placeholder table.
// The source registry remains the owner of every entry's URL, phase and permission.
//
// The entry's own guards run before the shell table exactly as they do for every other entry, with
// one addition: Settings also opens for a caller that holds any tab's own code (`entryAlternative`),
// so a role with `membership:read` but no `organization:read` reaches its Members tab. A caller with
// neither is still refused on the entry with `/forbidden`.

import { inject, type Type } from '@angular/core';
import {
  PRIMARY_OUTLET,
  Router,
  type CanActivateFn,
  type Route,
  type Routes,
  type UrlTree,
} from '@angular/router';

import { devRoutes } from './core/dev-routes/dev-routes';
import { AUTH_ROUTES } from './features/auth/auth.routes';
import { TRACKER_PUBLIC_ROUTES } from './features/integrations/tracker-public.routes';
import {
  authGuard,
  landingRedirectGuard,
  orgLandingGuard,
  orgScopeGuard,
  permissionGuard,
  phaseGuard,
  projectScopeGuard,
} from './core/guards';
import type { NavEntry } from './shell/nav/nav.models';
import { NAV_ENTRIES } from './shell/nav/nav-registry';
import { availableSettingsTabs } from './features/settings/settings-tabs';

/**
 * The lazy route table of each `features/<area>` folder. A registry row whose `area` is not named
 * here is a build error at module load rather than a dead navigation entry — the map is the only
 * place an area folder is named, and each loader is a static `import()` so the bundler can split it.
 */
const AREA_ROUTES: Readonly<Record<string, () => Promise<Routes>>> = {
  authoring: () => import('./features/authoring/authoring.routes').then((m) => m.routes),
  availability: () => import('./features/availability/availability.routes').then((m) => m.routes),
  catalog: () => import('./features/catalog/catalog.routes').then((m) => m.routes),
  deploy: () => import('./features/deploy/deploy.routes').then((m) => m.routes),
  failures: () => import('./features/failures/failures.routes').then((m) => m.routes),
  integrations: () => import('./features/integrations/integrations.routes').then((m) => m.routes),
  knowledge: () => import('./features/knowledge/knowledge.routes').then((m) => m.routes),
  onboarding: () => import('./features/onboarding/onboarding.routes').then((m) => m.routes),
  'org-overview': () => import('./features/org-overview/org-overview.routes').then((m) => m.routes),
  policies: () => import('./features/policies/policies.routes').then((m) => m.routes),
  project: () => import('./features/project/project.routes').then((m) => m.routes),
  quality: () => import('./features/quality/quality.routes').then((m) => m.routes),
  releases: () => import('./features/releases/releases.routes').then((m) => m.routes),
  repairs: () => import('./features/repairs/repairs.routes').then((m) => m.routes),
  runs: () => import('./features/runs/runs.routes').then((m) => m.routes),
  scripts: () => import('./features/scripts/scripts.routes').then((m) => m.routes),
  settings: () => import('./features/settings/settings.routes').then((m) => m.routes),
  studio: () => import('./features/studio/studio.routes').then((m) => m.routes),
  suites: () => import('./features/suites/suites.routes').then((m) => m.routes),
};

/**
 * The entries that already have a real screen, so they load that component instead of the area's
 * placeholder table. Every other entry is a `RouteStubPage` until its feature story lands.
 */
const ENTRY_PAGES: Readonly<Record<string, () => Promise<Type<unknown>>>> = {
  'org-overview': () =>
    import('./features/org-overview/org-overview.page').then((m) => m.OrgOverviewPage),
  overview: () => import('./features/project/overview.page').then((m) => m.ProjectOverviewPage),
  quota: () => import('./features/usage/usage-credits.page').then((m) => m.UsageCreditsPage),
};

/** Entry-specific tables let the Settings shell and other delivered flows mount their own children. */
const ENTRY_ROUTES: Readonly<Record<string, () => Promise<Routes>>> = {
  authoring: () => import('./features/authoring/authoring-tree.routes').then((m) => m.routes),
  settings: () => import('./features/settings/settings-shell.routes').then((m) => m.routes),
  members: () => import('./features/settings/members/members.routes').then((m) => m.routes),
  audit: () => import('./features/settings/audit/audit.routes').then((m) => m.routes),
  support: () =>
    import('./features/settings/support-access/support-access.routes').then((m) => m.routes),
  'ai-settings': () =>
    import('./features/authoring/ai-settings/ai-settings.routes').then((m) => m.routes),
  'pending-changes': () =>
    import('./features/authoring/pending-changes/pending-changes.routes').then((m) => m.routes),
};

/** The lazy loader of one area, or a load-time failure naming the missing folder. */
function areaRoutesOf(entry: NavEntry): () => Promise<Routes> {
  const loadArea = AREA_ROUTES[entry.area];
  if (loadArea === undefined) {
    throw new Error(
      `NAV_ENTRIES['${entry.id}'] names area '${entry.area}', but app.routes.ts has no ` +
        `features/${entry.area}/${entry.area}.routes.ts loader for it`,
    );
  }
  return loadArea;
}

/**
 * Settings holds tabs with their own grants, so a caller with one tab (and no `organization:read`)
 * still opens it; the tab guards decide what renders inside. A reader follows a generation URL
 * too: the screen shows the run without any action.
 */
function entryAlternative(
  entry: NavEntry,
): ((has: (code: string) => boolean) => boolean) | undefined {
  if (entry.id === 'settings') return (has) => availableSettingsTabs(has).length > 0;
  return entry.id === 'generation' ? (has) => has('authoring:read') : undefined;
}

/**
 * One navigation entry as a route: the registry's segment, the phase gate and then the permission
 * gate (both `CanMatchFn`, so a refusal never instantiates the page), and the entry id the page
 * reads its label from. The page comes from `ENTRY_PAGES` when the entry has a real screen, else
 * from `ENTRY_ROUTES` when it owns a table, else from its area's placeholder table.
 */
function entryRoute(entry: NavEntry): Route {
  const page = ENTRY_PAGES[entry.id];
  const table = ENTRY_ROUTES[entry.id];
  const common = {
    path: entry.segment,
    canMatch: [phaseGuard(entry), permissionGuard(entry.permission, entryAlternative(entry))],
    data: { entryId: entry.id },
  };
  if (page !== undefined) {
    return { ...common, data: { ...common.data, pageHeadingLevel: 1 }, loadComponent: page };
  }
  return { ...common, loadChildren: table ?? areaRoutesOf(entry) };
}

/**
 * The entry that mounts an entry's route: an entry whose `segment` is a single segment owns its
 * route; a nested entry (`catalog/mappings`) is mounted by the area table of the entry owning its
 * first segment (`catalog`), so it registers no second route.
 */
function owningEntry(entry: NavEntry): NavEntry {
  const path = entry.segment.split('/');
  if (path.length === 1) return entry;
  const owner = NAV_ENTRIES.find(
    (candidate) => candidate.scope === entry.scope && candidate.segment === path[0],
  );
  if (owner === undefined) {
    throw new Error(
      `NAV_ENTRIES['${entry.id}'] nests under '${path[0]}', but no ${entry.scope}-scope entry owns it`,
    );
  }
  return owner;
}

/** The target URL tree of an old entry address, keeping its query string and fragment. */
export function legacyRedirectTree(entry: NavEntry, router: Router, url: string): UrlTree {
  const source = router.parseUrl(url);
  const primary = source.root.children[PRIMARY_OUTLET];
  const segments = primary?.segments.map((segment) => segment.path) ?? [];
  const anchor = entry.scope === 'org' ? 'orgs' : 'projects';
  const index = segments.indexOf(anchor);
  if (index < 0 || segments.at(-1) !== entry.legacySegment) return source;
  const prefix = segments.slice(0, index + 2);
  return router.createUrlTree(['/', ...prefix, ...entry.segment.split('/')], {
    queryParams: source.queryParams,
    ...(source.fragment === null ? {} : { fragment: source.fragment }),
  });
}

/** An old address is matched only when its target would be, then navigates to the current path. */
function legacyRedirectRoute(entry: NavEntry): Route {
  const owner = owningEntry(entry);
  const ownerRoutes = owner.scope === 'org' ? ORG_SCOPE_ENTRY_ROUTES : PROJECT_SCOPE_ENTRY_ROUTES;
  const ownerRoute = ownerRoutes.find((route) => route.data?.['entryId'] === owner.id);
  if (ownerRoute === undefined || ownerRoute.canMatch === undefined) {
    throw new Error(`NAV_ENTRIES['${entry.id}'] has no guarded route for its owner '${owner.id}'`);
  }
  const redirect: CanActivateFn = (_route, state) =>
    legacyRedirectTree(entry, inject(Router), state.url);
  return {
    path: entry.legacySegment as string,
    pathMatch: 'full',
    canMatch: ownerRoute.canMatch,
    canActivate: [redirect],
    children: [],
    data: { legacyEntryId: entry.id },
  };
}

/**
 * The routes of every org-scope entry (`/orgs/:orgId/<segment>`). Exported so the router spec can
 * mount the real table under a stub shell: the shell host and the pattern pages are the only
 * components a jsdom spec replaces.
 */
export const ORG_SCOPE_ENTRY_ROUTES: readonly Route[] = NAV_ENTRIES.filter(
  (entry) => entry.scope === 'org' && !entry.segment.includes('/'),
).map(entryRoute);

/** The same for the project-scope entries (`/orgs/:orgId/projects/:projectId/<segment>`). */
export const PROJECT_SCOPE_ENTRY_ROUTES: readonly Route[] = NAV_ENTRIES.filter(
  (entry) => entry.scope === 'project' && !entry.segment.includes('/'),
).map(entryRoute);

/** Old entry addresses (one address per screen): guarded like their target, then redirected. */
export const LEGACY_PROJECT_ENTRY_ROUTES: readonly Route[] = NAV_ENTRIES.filter(
  (entry) => entry.scope === 'project' && entry.legacySegment !== undefined,
).map(legacyRedirectRoute);
export const LEGACY_ORG_ENTRY_ROUTES: readonly Route[] = NAV_ENTRIES.filter(
  (entry) => entry.scope === 'org' && entry.legacySegment !== undefined,
).map(legacyRedirectRoute);

export const routes: Routes = [
  // Review-only routes first, so no product path can shadow them. Production spreads nothing:
  // `dev-routes.ts` is the empty stand-in (see its module comment).
  ...devRoutes(),

  // Outside the shell: a signed-out visitor must not see a navigation they cannot use.
  // 09.1.1-T5.1 replaced the T4 placeholder with the real flow: `/login` (provider buttons, the
  // validated `returnUrl`, the reason notice) and `/auth/callback` (the post-login landing).
  ...AUTH_ROUTES,
  ...TRACKER_PUBLIC_ROUTES,

  // The reader of a share link has no account, so it sits outside the shell and its guards.
  {
    path: 'shared/report',
    title: $localize`:@@authoring.reports.public.page-title:Shared test report · Evidgate`,
    loadComponent: () =>
      import('./features/shared-report/shared-report.page').then((m) => m.SharedReportPage),
  },

  {
    path: '',
    loadComponent: () => import('./shell/layout/shell.component').then((m) => m.ShellComponent),
    children: [
      // `/` decides where a session lands and mounts nothing itself.
      { path: '', pathMatch: 'full', canActivate: [landingRedirectGuard], children: [] },

      {
        path: 'orgs/:orgId',
        canMatch: [authGuard, orgScopeGuard],
        children: [
          // `orgLandingGuard` answers with a redirect, so this route never renders: `children: []`
          // is what makes it a valid component-less match in v22 (a route with neither a component
          // nor children fails NG04014).
          { path: '', pathMatch: 'full', canActivate: [orgLandingGuard], children: [] },

          {
            path: 'projects/:projectId',
            canMatch: [projectScopeGuard],
            children: [
              { path: '', pathMatch: 'full', redirectTo: 'overview' },
              {
                path: 'authoring/cases/:caseId',
                loadChildren: () =>
                  import('./features/authoring/editor/editor.routes').then((m) => m.routes),
              },
              ...PROJECT_SCOPE_ENTRY_ROUTES,
              ...LEGACY_PROJECT_ENTRY_ROUTES,
            ],
          },

          ...ORG_SCOPE_ENTRY_ROUTES,
          ...LEGACY_ORG_ENTRY_ROUTES,
        ],
      },

      {
        path: 'forbidden',
        loadComponent: () => import('./shell/pages/forbidden.page').then((m) => m.ForbiddenPage),
      },
      {
        path: 'welcome',
        loadComponent: () =>
          import('./shell/pages/no-organization.page').then((m) => m.NoOrganizationPage),
      },
      {
        path: 'unavailable',
        loadComponent: () =>
          import('./shell/pages/service-unavailable.page').then((m) => m.ServiceUnavailablePage),
      },
      // The only wildcard: the shell route matches every URL, so an unknown path, a foreign org or
      // project id and a phase-hidden entry all land here, with the shell around them.
      {
        path: '**',
        data: { hideBreadcrumbs: true },
        loadComponent: () => import('./shell/pages/not-found.page').then((m) => m.NotFoundPage),
      },
    ],
  },
];
