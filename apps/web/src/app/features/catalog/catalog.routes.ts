import type { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    loadComponent: () => import('./case-list.page').then((m) => m.CaseListPage),
  },
  {
    path: 'mappings',
    title: $localize`:@@catalog.mappings.title:Mapping resolution`,
    loadComponent: () => import('./mappings/case-mapping.page').then((m) => m.CaseMappingPage),
  },
];
