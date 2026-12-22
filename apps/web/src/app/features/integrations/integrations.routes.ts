import type { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    loadComponent: () =>
      import('./tracker-integrations.page').then((m) => m.TrackerIntegrationsPage),
    data: { pageHeadingLevel: 1 },
  },
];
