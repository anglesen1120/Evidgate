import type { Routes } from '@angular/router';

import { requireSession } from './session/session.guard';
import { API_TOKEN_GROUP } from './settings/api-token.group';
import { SETTINGS_GROUP } from './settings/settings-group';

export const routes: Routes = [
  {
    path: 'sign-in',
    title: $localize`:@@console.sign-in.title:Operator sign-in`,
    loadComponent: () => import('./sign-in/sign-in.page').then((m) => m.SignInPage),
  },
  {
    path: '',
    canActivate: [requireSession],
    loadComponent: () => import('./shell/shell.component').then((m) => m.ShellComponent),
    children: [
      {
        path: 'settings',
        title: API_TOKEN_GROUP.title,
        providers: [{ provide: SETTINGS_GROUP, useValue: API_TOKEN_GROUP }],
        loadComponent: () => import('./settings/settings.page').then((m) => m.SettingsPage),
      },
      {
        path: 'ai',
        title: $localize`:@@console.ai.title:AI settings`,
        loadComponent: () => import('./ai-settings/ai-settings.page').then((m) => m.AiSettingsPage),
      },
      {
        path: 'customer-sign-in',
        title: $localize`:@@console.sign-in-settings.heading:Customer sign-in and mail`,
        loadComponent: () =>
          import('./customer-sign-in/customer-sign-in.page').then((m) => m.CustomerSignInPage),
      },
      {
        path: 'plans',
        title: $localize`:@@console.plans.title:Plans and quotas`,
        loadComponent: () => import('./plans/plans.page').then((m) => m.PlansPage),
      },
      {
        // One route for the list and for an open organization, so the screen is reused between them.
        matcher: (segments) =>
          segments[0]?.path === 'tenants' && segments.length <= 2
            ? {
                consumed: segments,
                posParams: segments[1] ? { orgId: segments[1] } : {},
              }
            : null,
        title: $localize`:@@console.tenants.title:Tenants and support`,
        loadComponent: () => import('./tenants/tenants.page').then((m) => m.TenantsPage),
      },
      { path: '', pathMatch: 'full', redirectTo: 'settings' },
    ],
  },
  { path: '**', redirectTo: 'settings' },
];
