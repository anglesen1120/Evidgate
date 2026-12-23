import type { Routes } from '@angular/router';

import { requireSession } from './session/session.guard';

export const routes: Routes = [
  {
    path: 'sign-in',
    title: $localize`:@@console.sign-in.title:Operator sign-in`,
    loadComponent: () => import('./sign-in/sign-in.page').then((m) => m.SignInPage),
  },
  {
    path: 'settings',
    title: $localize`:@@console.settings.api-token.title:Settings: API token lifetime`,
    canActivate: [requireSession],
    loadComponent: () =>
      import('./settings/api-token-settings.page').then((m) => m.ApiTokenSettingsPage),
  },
  { path: '**', redirectTo: 'settings' },
];
