// The route table at router level, against the real guards, the real entry routes and the real
// `SessionStore` — only the two seams that talk to the server are faked (`IdentityDataService` and
// `EffectivePermissionsSource`), because the point of these cases is what the client decides from a
// server-declared set, not what the server answers.
//
// What is stubbed, and why: `app.routes.ts` is imported unchanged and walked, replacing only the
// *components* whose own specs cover their templates — the shell host and the four pattern pages,
// which the table loads through `loadComponent`, and the Settings shell's three pages — with
// marker components. Every route, guard, `data.entryId` and lazy boundary in the table under test
// is the production one; `GenerationPage` and `ProjectOverviewPage` are rendered for real, and the
// Settings shell table is reached through its real `ENTRY_ROUTES` override.
//
// The five behaviours these cases cover:
//   - a route whose permission the server-declared set lacks is not matched → `/forbidden`;
//   - a foreign org id, a foreign project id and a made-up path render the SAME not-found page;
//   - a later-phase entry does not match in the G1 build → not found;
//   - an anonymous session is sent to `/login` with the original URL;
//   - an empty permission set sends every active entry to `/forbidden`;
// plus the two landing rules (first org/project, and a reader's deep link to the generation screen).

import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, UrlTree, provideRouter } from '@angular/router';

import { AiSettingsDataService } from './core/data/ai-settings-data.service';
import { AuthoringAttachmentDataService } from './core/data/authoring-attachment-data.service';
import { AuthoringGenerationDataService } from './core/data/authoring-generation-data.service';
import { SessionStore } from './core/session/session.store';
import { AuthoringDataService } from './features/authoring/authoring-data.service';
import { provideLayoutTestStubs } from './shared/testing/layout.testing';
import { ACTIVE_PHASE } from './shell/nav/product-phase';
import {
  LEGACY_PROJECT_ENTRY_ROUTES,
  PROJECT_SCOPE_ENTRY_ROUTES,
  legacyRedirectTree,
} from './app.routes';
import { NotFoundPage } from './shell/pages/not-found.page';
import { NAV_ENTRIES } from './shell/nav/nav-registry';
import {
  BASE_PERMISSIONS,
  entryWithPermission,
  FakeIdentityData,
  FORBIDDEN_MARKER,
  FOREIGN_ORG_ID,
  FOREIGN_PROJECT_ID,
  LoginStub,
  NOT_FOUND_MARKER,
  ORG,
  PROJECT,
  renderedMarker,
  setUp,
  urlOf,
} from './app.routes.test-support';

describe('App routes (09.1.1-T4.1)', () => {
  provideLayoutTestStubs();

  it('does not match a route whose permission the server-declared set lacks (AC4)', async () => {
    const authoring = entryWithPermission('authoring:read');
    const { harness } = await setUp();
    const router = TestBed.inject(Router);

    // `project:read` is present, `authoring:read` is not: the route exists, the grant does not.
    await harness.navigateByUrl(urlOf(authoring));

    expect(router.url).toBe('/forbidden');
    expect(renderedMarker()).toBe(FORBIDDEN_MARKER);
  });

  it('renders the same not-found page for a foreign org, a foreign project and an unknown path', async () => {
    const { harness } = await setUp();
    const router = TestBed.inject(Router);
    const foreignOrgUrl = `/orgs/${FOREIGN_ORG_ID}/overview`;
    const foreignProjectUrl = `/orgs/${ORG.id}/projects/${FOREIGN_PROJECT_ID}/overview`;
    const unknownUrl = '/no-such-screen';

    // A foreign id must never become a 403: that would confirm the id exists in another tenant.
    // The scope guards refuse the match, so the wildcard answers exactly like it does for a path
    // that exists nowhere.
    await harness.navigateByUrl(foreignOrgUrl);
    expect(renderedMarker()).toBe(NOT_FOUND_MARKER);
    expect(router.url).toBe(foreignOrgUrl);

    await harness.navigateByUrl(foreignProjectUrl);
    expect(renderedMarker()).toBe(NOT_FOUND_MARKER);
    expect(router.url).toBe(foreignProjectUrl);

    await harness.navigateByUrl(unknownUrl);
    expect(renderedMarker()).toBe(NOT_FOUND_MARKER);
    expect(router.url).toBe(unknownUrl);
  });

  it('does not match a later-phase entry in the G1 build', async () => {
    const laterPhase = NAV_ENTRIES.find((candidate) => candidate.phase !== ACTIVE_PHASE);
    if (laterPhase === undefined) {
      throw new Error('NAV_ENTRIES has no entry from a later phase to check the phase gate with');
    }
    const { harness } = await setUp();

    await harness.navigateByUrl(urlOf(laterPhase));

    // Hidden, never teased: the entry is as absent as a path that does not exist.
    expect(renderedMarker()).toBe(NOT_FOUND_MARKER);
    expect(TestBed.inject(Router).url).toBe(urlOf(laterPhase));
  });

  it('keeps the mapping screen behind the catalog entry, deep links included', async () => {
    const catalog = entryWithPermission('case:read');
    const { harness } = await setUp();
    const url = `${urlOf(catalog)}/mappings`;

    await harness.navigateByUrl(url);

    // The catalog is a later phase than this build, so its child route is as absent as the entry.
    expect(catalog.phase).not.toBe(ACTIVE_PHASE);
    expect(renderedMarker()).toBe(NOT_FOUND_MARKER);
    expect(TestBed.inject(Router).url).toBe(url);
  });

  it('moves the old mapping address to catalog/mappings with query and fragment, under the target guards', async () => {
    const mapping = NAV_ENTRIES.find((entry) => entry.id === 'mapping');
    const catalog = NAV_ENTRIES.find((entry) => entry.id === 'catalog');
    if (mapping === undefined || catalog === undefined) {
      throw new Error('NAV_ENTRIES must declare the mapping and catalog entries');
    }
    const { harness } = await setUp();
    const router = TestBed.inject(Router);
    const targetRoute = PROJECT_SCOPE_ENTRY_ROUTES.find(
      (route) => route.data?.['entryId'] === catalog.id,
    );
    const legacy = LEGACY_PROJECT_ENTRY_ROUTES.find(
      (route) => route.data?.['legacyEntryId'] === mapping.id,
    );
    expect(mapping.segment).toBe('catalog/mappings');
    expect(mapping.legacySegment).toBe('mapping');
    expect(legacy?.path).toBe('mapping');
    expect(legacy?.pathMatch).toBe('full');
    expect(legacy?.canMatch).toBe(targetRoute?.canMatch);
    expect(legacy?.canActivate).toHaveLength(1);
    expect(typeof legacy?.canActivate?.[0]).toBe('function');
    expect(legacy?.redirectTo).toBeUndefined();

    const tree = legacyRedirectTree(
      mapping,
      router,
      `/orgs/${ORG.id}/projects/${PROJECT.id}/mapping?state=unmapped&id=m-1#row-2`,
    );
    expect(tree).toBeInstanceOf(UrlTree);
    expect(router.serializeUrl(tree)).toBe(`${urlOf(mapping)}?state=unmapped&id=m-1#row-2`);

    // G2 is closed in this build: the old address is as absent as the target and an unknown path.
    const targetUrl = `${urlOf(catalog)}/mappings?state=unmapped#row-2`;
    const legacyUrl = `/orgs/${ORG.id}/projects/${PROJECT.id}/mapping?state=unmapped#row-2`;
    for (const url of [targetUrl, legacyUrl]) {
      await harness.navigateByUrl(url);
      expect(renderedMarker()).toBe(NOT_FOUND_MARKER);
      expect(router.url).toBe(url);
    }
  });

  it('redirects the old mapping address through its canActivate guard with query and fragment', async () => {
    const mapping = NAV_ENTRIES.find((entry) => entry.id === 'mapping');
    const legacy = LEGACY_PROJECT_ENTRY_ROUTES.find(
      (route) => route.data?.['legacyEntryId'] === 'mapping',
    );
    if (mapping === undefined || legacy?.canActivate === undefined) {
      throw new Error('mapping legacy route must carry its redirect activation guard');
    }
    TestBed.configureTestingModule({
      imports: [NotFoundPage],
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([
          {
            path: 'orgs/:orgId/projects/:projectId/mapping',
            pathMatch: 'full',
            canActivate: legacy.canActivate,
            children: [],
          },
          { path: '**', component: NotFoundPage },
        ]),
      ],
    });
    const router = TestBed.inject(Router);

    await router.navigateByUrl(
      `/orgs/${ORG.id}/projects/${PROJECT.id}/mapping?state=unmapped&id=m-1#row-2`,
    );

    expect(router.url).toBe(`${urlOf(mapping)}?state=unmapped&id=m-1#row-2`);
  });

  it('sends an anonymous session to /login, carrying the attempted URL for a deep link', async () => {
    const identity = new FakeIdentityData();
    identity.signedIn = false;
    const { harness } = await setUp(identity);
    const router = TestBed.inject(Router);

    // The root attempt is the root itself, so it needs no `returnUrl` (landing.guard.ts).
    await harness.navigateByUrl('/', LoginStub);
    expect(router.url.split('?')[0]).toBe('/login');

    // A deep link does: it is the URL the sign-in flow has to come back to.
    const deepLink = `/orgs/${ORG.id}/projects/${PROJECT.id}/overview`;
    await harness.navigateByUrl(deepLink, LoginStub);
    const url = router.url;
    expect(url.split('?')[0]).toBe('/login');
    expect(url).toContain('returnUrl=');
    expect(decodeURIComponent(url)).toContain(deepLink);
    expect(renderedMarker()).toBe('login-stub');
  });

  it.each([
    { path: '/sign-in/magic', session: 'anonymous', marker: 'magic-link-stub' },
    { path: '/sign-in/magic', session: 'signed-in', marker: 'magic-link-stub' },
    { path: '/invite', session: 'anonymous', marker: 'invite-stub' },
    { path: '/invite', session: 'signed-in', marker: 'invite-stub' },
  ])('keeps $path on its URL for a $session session', async ({ path, session, marker }) => {
    const identity = new FakeIdentityData();
    identity.signedIn = session === 'signed-in';
    const { harness } = await setUp(identity);

    await harness.navigateByUrl(path);

    expect(TestBed.inject(Router).url).toBe(path);
    expect(renderedMarker()).toBe(marker);
  });

  it('opens the generation screen for a reader who cannot generate', async () => {
    TestBed.overrideProvider(AuthoringGenerationDataService, { useValue: {} });
    TestBed.overrideProvider(AuthoringAttachmentDataService, { useValue: {} });
    TestBed.overrideProvider(AuthoringDataService, {
      useValue: { listTree: () => Promise.resolve({ items: [], next_cursor: null }) },
    });
    TestBed.overrideProvider(AiSettingsDataService, {
      useValue: { read: () => Promise.resolve({ view: { version_no: 1 }, etag: '"1"' }) },
    });
    const entry = NAV_ENTRIES.find((candidate) => candidate.id === 'generation')!;
    const { harness } = await setUp(
      new FakeIdentityData(),
      new Set([...BASE_PERMISSIONS, 'authoring:read']),
    );

    await harness.navigateByUrl(urlOf(entry));

    // The harness's own outlet renders the shell host stub, so `navigateByUrl`'s expected-component
    // form can only be used for a route mounted outside the shell (the `/login` cases above): the
    // page under the shell is asserted on what it rendered.
    expect(TestBed.inject(Router).url).toBe(urlOf(entry));
    expect(document.querySelector('h1')?.textContent?.trim()).toBe(entry.label);
  });

  it('lands on the first org and its first project', async () => {
    const { harness } = await setUp();

    await harness.navigateByUrl('/');

    expect(TestBed.inject(Router).url).toBe(`/orgs/${ORG.id}/projects/${PROJECT.id}/overview`);
    expect(document.querySelector('h1')?.textContent?.trim()).toBe('Project overview');
    expect(document.querySelector('app-page-header .header-description')?.textContent).toContain(
      PROJECT.name,
    );
  });

  it('keeps the overview URL and selected project in sync when Home redirects back to it', async () => {
    const { harness } = await setUp();
    const overview = `/orgs/${ORG.id}/projects/${PROJECT.id}/overview`;
    await harness.navigateByUrl(overview);

    await harness.navigateByUrl('/');

    expect(TestBed.inject(Router).url).toBe(overview);
    expect(TestBed.inject(SessionStore).currentProject()?.id).toBe(PROJECT.id);
  });

  it('sends every active entry to /forbidden when the server declares no permission', async () => {
    const { harness } = await setUp(new FakeIdentityData(), new Set<string>());
    const router = TestBed.inject(Router);

    for (const entry of NAV_ENTRIES.filter((candidate) => candidate.phase === ACTIVE_PHASE)) {
      await harness.navigateByUrl(urlOf(entry));
      expect(router.url, `entry '${entry.id}' should have been refused`).toBe('/forbidden');
    }
  });
});
