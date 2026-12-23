// The `authoring` area's fallback table: the entries of this area without a table of their own.
// `authoring` itself mounts from `authoring-tree.routes.ts`; `generation` is the only other one.

import type { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    loadComponent: () => import('./generation/generation.page').then((m) => m.GenerationPage),
    data: { pageHeadingLevel: 1 },
  },
];
