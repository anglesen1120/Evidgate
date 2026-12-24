import type { NavEntry } from './nav.models';
import { MANUAL_RUN_NAV_DETAILS } from './manual-run-nav-details';
import { REPORT_NAV_DETAILS } from './report-nav-details';

// The screens that hang under the authoring destination; kept apart to hold the registry's size.
export const AUTHORING_NAV_DETAILS: NonNullable<NavEntry['details']> = [
  {
    path: ['cases', ':caseId'],
    label: $localize`:@@shell.screen.case-editor:Test case editor`,
  },
  {
    path: ['import-export'],
    label: $localize`:@@shell.screen.import-export:Import and export`,
  },
  {
    path: ['requirements'],
    label: $localize`:@@shell.screen.requirements:Requirements`,
  },
  {
    path: ['requirements', 'new'],
    label: $localize`:@@shell.screen.requirement-new:New requirement`,
  },
  {
    path: ['requirements', ':requirementId'],
    label: $localize`:@@shell.screen.requirement-detail:Requirement`,
  },
  ...REPORT_NAV_DETAILS,
  ...MANUAL_RUN_NAV_DETAILS,
];
