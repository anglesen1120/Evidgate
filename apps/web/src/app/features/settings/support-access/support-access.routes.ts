import type { Routes } from '@angular/router';
import { SupportAccessPage } from './support-access.page';

export const routes: Routes = [
  { path: '', pathMatch: 'full', component: SupportAccessPage, data: { pageHeadingLevel: 1 } },
];
