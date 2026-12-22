import type { NavEntry } from './nav.models';

// The test-report screens under the authoring destination; kept apart to hold the registry's size.
export const REPORT_NAV_DETAILS: NonNullable<NavEntry['details']> = [
  {
    path: ['reports'],
    label: $localize`:@@shell.screen.test-reports:Test reports`,
  },
  {
    path: ['reports', 'new'],
    label: $localize`:@@shell.screen.test-report-new:New report`,
  },
  {
    path: ['reports', ':reportId'],
    label: $localize`:@@shell.screen.test-report-detail:Report`,
  },
];
