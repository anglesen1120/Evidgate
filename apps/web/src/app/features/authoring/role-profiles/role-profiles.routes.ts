import type { CanDeactivateFn, Route, Routes } from '@angular/router';

import { permissionGuard } from '../../../core/guards';
import { AI_READ } from '../ai-settings/ai-settings.model';

/** The editor answers for its own draft; structural so the route table stays lazy. */
const unsavedDraftGuard: CanDeactivateFn<{ confirmLeave(): Promise<boolean> }> = (editor) =>
  editor.confirmLeave();

const editor: Omit<Route, 'path'> = {
  canMatch: [permissionGuard(AI_READ)],
  canDeactivate: [unsavedDraftGuard],
  data: { pageHeadingLevel: 1 },
  loadComponent: () => import('./role-profile-editor.page').then((m) => m.RoleProfileEditorPage),
};

export const routes: Routes = [
  {
    path: '',
    canMatch: [permissionGuard(AI_READ)],
    data: { pageHeadingLevel: 1 },
    loadComponent: () => import('./role-profiles.page').then((m) => m.RoleProfilesPage),
  },
  { path: 'new', ...editor },
  { path: ':profileId', ...editor },
];
