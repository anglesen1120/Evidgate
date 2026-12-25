// The lazy route table of the `releases` area. `app.routes.ts` mounts it at the segment of the
// `releases` entry in `NAV_ENTRIES`, so this module repeats no segment, permission or label; the
// entry-level guards (`phaseGuard`, `permissionGuard`) live on the route that loads it.

import type { Routes } from '@angular/router';

/** The release list and one release; both own the page heading. */
export const routes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    loadComponent: () =>
      import('./release-list/release-list.page').then((module) => module.ReleaseListPage),
    data: { pageHeadingLevel: 1 },
  },
  {
    path: ':releaseId',
    loadComponent: () =>
      import('./release-view/release-view.page').then((module) => module.ReleaseViewPage),
    data: { pageHeadingLevel: 1 },
  },
];
