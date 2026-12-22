// Entry guards and navigation metadata stay on the shell route; `new` precedes `:requirementId`.

import type { Routes } from '@angular/router';
import { requirementsUnsavedGuard } from './requirement-editor-leave';

export const requirementsRoutes: Routes = [
  {
    path: 'requirements',
    loadComponent: () => import('./requirements.page').then((m) => m.RequirementsPage),
    data: { pageHeadingLevel: 1 },
    // The page is reused between requirements, so the guard must also run for child changes.
    runGuardsAndResolvers: 'always',
    canDeactivate: [requirementsUnsavedGuard],
    children: [
      { path: '', pathMatch: 'full', children: [] },
      { path: 'new', data: { requirementMode: 'new' }, children: [] },
      { path: ':requirementId', children: [] },
    ],
  },
];
