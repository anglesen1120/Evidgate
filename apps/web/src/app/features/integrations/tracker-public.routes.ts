import type { Routes } from '@angular/router';

/** Outside the shell with no guard: a signed-out visitor still gets the answer. */
export const TRACKER_PUBLIC_ROUTES: Routes = [
  {
    path: 'tracker-connection-incomplete',
    title: $localize`:@@tracker.incomplete.page-title:Connection not completed · Evidgate`,
    loadComponent: () =>
      import('./tracker-connection-incomplete.page').then((m) => m.TrackerConnectionIncompletePage),
  },
];
