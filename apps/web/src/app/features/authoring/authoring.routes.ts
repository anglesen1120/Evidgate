// The `authoring` area's fallback table: the entries of this area without a table of their own.
// `authoring` itself mounts from `authoring-tree.routes.ts`; `generation` is the only other one.

import type { Routes } from '@angular/router';

import { generationUploadGuard } from './generation/generation-leave';

export const routes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    canDeactivate: [generationUploadGuard],
    loadComponent: () => import('./generation/generation.page').then((m) => m.GenerationPage),
    data: { pageHeadingLevel: 1 },
  },
];
