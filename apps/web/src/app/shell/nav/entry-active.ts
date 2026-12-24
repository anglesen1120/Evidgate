// Whether an entry's screens are open in this build, for links and copy outside the sidebar. A link
// to a closed entry ends on Not found, because `phaseGuard` answers the same question.

import { InjectionToken } from '@angular/core';

import { NAV_ENTRIES } from './nav-registry';
import { isEntryActive } from './product-phase';

export function isEntryIdActive(id: string): boolean {
  const entry = NAV_ENTRIES.find((candidate) => candidate.id === id);
  return entry !== undefined && isEntryActive(entry);
}

/** Injected rather than imported, so a spec can answer both ways. */
export const ENTRY_ACTIVE = new InjectionToken<(id: string) => boolean>('ENTRY_ACTIVE', {
  providedIn: 'root',
  factory: () => isEntryIdActive,
});
