// Entry guards and navigation metadata stay on the shell route; `new` precedes `:requirementId`.

import type { Routes } from '@angular/router';

export const requirementsRoutes: Routes = [
  {
    path: 'requirements',
    loadComponent: () => import('./requirements.page').then((m) => m.RequirementsPage),
    data: { pageHeadingLevel: 1 },
    children: [
      { path: '', pathMatch: 'full', children: [] },
      { path: 'new', data: { requirementMode: 'new' }, children: [] },
      { path: ':requirementId', children: [] },
    ],
  },
];
