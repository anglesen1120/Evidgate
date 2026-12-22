import type { NavEntry } from './nav.models';

// The optional Jira / Linear page of a project; kept apart to hold the registry's size.
export const TRACKER_NAV_ENTRY: NavEntry = {
  id: 'trackers',
  screenId: '45',
  group: 'authoring',
  phase: 'G1',
  order: 7,
  icon: 'plug',
  scope: 'project',
  segment: 'trackers',
  permission: 'project:read',
  area: 'integrations',
  label: $localize`:@@shell.nav.trackers:Integrations`,
};
