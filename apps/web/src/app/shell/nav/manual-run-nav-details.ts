import type { NavEntry } from './nav.models';

// The manual run screens under the authoring destination; kept apart to hold the registry's size.
export const MANUAL_RUN_NAV_DETAILS: NonNullable<NavEntry['details']> = [
  {
    path: ['manual-runs'],
    label: $localize`:@@shell.screen.manual-runs:Manual runs`,
  },
  {
    path: ['manual-runs', 'new'],
    label: $localize`:@@shell.screen.manual-run-new:New manual run`,
  },
  {
    path: ['manual-runs', ':manualRunId'],
    label: $localize`:@@shell.screen.manual-run-detail:Manual run`,
  },
];
