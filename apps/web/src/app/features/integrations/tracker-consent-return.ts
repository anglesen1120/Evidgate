// Classifies a return from the tracker consent screen. The return carries no intent marker, and a
// read consent and a write consent share the same callback, so the list the page reads decides the
// outcome: an active connection that now holds the create-issue capability means issue creation
// was just turned on; a cancelled or failed return on an active connection was a write consent
// (connect is only offered when the connection is not active).
import type { TrackerConnectionDto, TrackerProviderId } from '../../core/data/tracker-data.service';

export type ConsentOutcome = 'connected' | 'cancelled' | 'failed';

export type ConsentVariant = ConsentOutcome | 'unconfirmed' | 'write_enabled' | 'write_unchanged';

export interface ConsentConnectionState {
  /** The provider's live connection exists after the return. */
  readonly active: boolean;
  /** That connection holds write consent (create-issue capability). */
  readonly createIssue: boolean;
}

export function connectionStateOf(
  items: readonly TrackerConnectionDto[],
  provider: TrackerProviderId,
): ConsentConnectionState {
  const active = items.find((item) => item.provider === provider && item.state === 'active');
  return { active: active !== undefined, createIssue: active?.capabilities.create_issue === true };
}

/** The notice variant a consent return shows, decided from the list the page read after it. */
export function consentVariant(
  outcome: ConsentOutcome,
  state: ConsentConnectionState,
): ConsentVariant {
  if (outcome === 'connected') {
    if (!state.active) return 'unconfirmed';
    return state.createIssue ? 'write_enabled' : 'connected';
  }
  if (state.active) return 'write_unchanged';
  return outcome;
}

/** True when a later list read shows the connection no longer supports what the notice announced. */
export function consentNoticeStale(
  variant: ConsentVariant,
  state: ConsentConnectionState,
): boolean {
  if (variant === 'connected') return !state.active;
  if (variant === 'write_enabled') return !state.active || !state.createIssue;
  if (variant === 'write_unchanged') return !state.active;
  return false;
}
