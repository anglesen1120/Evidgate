import type { ProductPhase } from '../../shell/nav/nav.models';
import { isSettingsTabAvailable, SETTINGS_TABS, type SettingsTabId } from './settings-tabs';

/**
 * The route to a Settings tab, or `null` when the caller cannot open it in this build: a header or
 * row link never leads to "Not found". `phaseReached` is a parameter only so a spec can exercise a
 * later phase.
 */
export function settingsTabLink(
  orgId: string | undefined,
  tabId: SettingsTabId,
  has: (code: string) => boolean,
  phaseReached?: (phase: ProductPhase) => boolean,
): readonly string[] | null {
  const tab = SETTINGS_TABS.find((candidate) => candidate.id === tabId);
  if (!orgId || !tab || !isSettingsTabAvailable(tab, has, phaseReached)) return null;
  return ['/orgs', orgId, 'settings', tab.segment];
}
