// Entry guards and navigation metadata stay on the shell route; `new` precedes `:reportId`.

import type { Routes } from '@angular/router';

export const reportsRoutes: Routes = [
  {
    path: 'reports',
    loadComponent: () => import('./report-history.page').then((m) => m.ReportHistoryPage),
    data: { pageHeadingLevel: 1 },
  },
  {
    path: 'reports/new',
    loadComponent: () => import('./report-builder.page').then((m) => m.ReportBuilderPage),
    data: { pageHeadingLevel: 1 },
  },
  {
    path: 'reports/:reportId',
    loadComponent: () => import('./report-view.page').then((m) => m.ReportViewPage),
    data: { pageHeadingLevel: 1 },
  },
];
