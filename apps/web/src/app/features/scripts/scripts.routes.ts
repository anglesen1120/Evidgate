// The lazy route table of the `scripts` area. `app.routes.ts` mounts it at the segment of every
// `NAV_ENTRIES` row whose `area` is `scripts`, one lazy chunk per area, so this module repeats no
// segment, permission or label.
//
// Nothing outside `features/scripts` imports a page from here except the dev mount; the
// entry-level guards (`phaseGuard`, `permissionGuard`) live on the route that loads it.

import type { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    loadComponent: () => import('./list/script-list.page').then((m) => m.ScriptListPage),
    data: { pageHeadingLevel: 1 },
  },
];
