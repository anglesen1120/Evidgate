import type { RequirementCoverageTargetDto } from '@evidgate/sdk';

export type LinkState = 'current' | 'changed' | 'unknown';

/** A value this client does not know, or one that contradicts `stale`, is never shown as current. */
export function linkState(target: RequirementCoverageTargetDto): LinkState {
  // Absent from an older server, where `stale` is the only signal.
  const state: string = target.state ?? (target.stale ? 'requirement_changed' : 'current');
  if (state === 'requirement_changed') return 'changed';
  return state === 'current' && !target.stale ? 'current' : 'unknown';
}
