// Entry guards and navigation metadata stay on the shell route.

import type { Routes } from '@angular/router';

import { AuthoringPage } from './authoring.page';
import { manualRunsRoutes } from './manual-runs/manual-runs.routes';
import { reportsRoutes } from './reports/reports.routes';
import { requirementsRoutes } from './requirements/requirements.routes';

export const routes: Routes = [
  { path: '', pathMatch: 'full', component: AuthoringPage, data: { pageHeadingLevel: 1 } },
  {
    path: 'import-export',
    loadComponent: () =>
      import('./import-export/import-export.page').then((m) => m.ImportExportPage),
    data: { pageHeadingLevel: 1 },
  },
  ...requirementsRoutes,
  ...reportsRoutes,
  ...manualRunsRoutes,
];
