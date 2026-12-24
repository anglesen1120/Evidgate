// Entry guards and navigation metadata stay on the shell route; `new` precedes `:manualRunId`.

import type { Routes } from '@angular/router';

import { manualRunLeaveGuard } from './manual-run-leave';

export const manualRunsRoutes: Routes = [
  {
    path: 'manual-runs',
    loadComponent: () => import('./manual-run-list.page').then((m) => m.ManualRunListPage),
    data: { pageHeadingLevel: 1 },
  },
  {
    path: 'manual-runs/new',
    loadComponent: () => import('./manual-run-create.page').then((m) => m.ManualRunCreatePage),
    data: { pageHeadingLevel: 1 },
  },
  {
    path: 'manual-runs/:manualRunId',
    loadComponent: () => import('./manual-run.page').then((m) => m.ManualRunPage),
    canDeactivate: [manualRunLeaveGuard],
    data: { pageHeadingLevel: 1 },
  },
];
