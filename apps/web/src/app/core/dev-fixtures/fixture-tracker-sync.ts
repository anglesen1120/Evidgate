// The fixture's sync state machine: one poll moves a queued run to running and the next poll to a
// finished outcome chosen by the `getTrackerSyncStatus` variant. Counts are fixed specimens.
import type { TrackerSyncStatusDto } from '@evidgate/sdk';
import { seedInstant } from './fixture-requirement-seed';
import { TRACKER_SYNC_REASONS } from '../data/tracker-reasons';
import type { ProviderSlot } from './fixture-tracker-state';

function syncCounts(created: number): TrackerSyncStatusDto['last_counts'] {
  return {
    read: 8,
    created,
    updated: 1,
    unchanged: 2,
    items_only: 3,
    skipped: 0,
    removed: 0,
  };
}

export function finishedSync(
  stored: TrackerSyncStatusDto,
  variant: string,
  now: string,
): TrackerSyncStatusDto {
  const token = variant.trim().replace(/_/g, '-').replace(/-/g, '_');
  const reasonToken =
    token === 'partial' ? 'throttled' : token === 'failed' ? 'unavailable' : token;
  const unknown = reasonToken === 'unknown_reason';
  const known = TRACKER_SYNC_REASONS.find((reason) => reason === reasonToken);
  const reason = unknown ? 'brand_new_reason' : (known ?? null);
  const incomplete = [
    'unauthorized',
    'forbidden',
    'needs_reauth',
    'disconnected',
    'failed',
    'unavailable',
    'invalid_response',
  ];
  const outcome =
    reason === null
      ? 'completed'
      : reason === 'skipped_items'
        ? 'completed'
        : incomplete.includes(reason)
          ? 'failed'
          : 'partial';
  return {
    ...stored,
    state: 'idle',
    trigger: null,
    next_sync_at: stored.next_sync_at ?? seedInstant(24 * 60),
    last_finished_at: now,
    last_completed_at: outcome === 'completed' ? now : stored.last_completed_at,
    last_outcome: outcome,
    last_reason: reason,
    last_counts: syncCounts(outcome === 'completed' ? 5 : 3),
  };
}

/** One poll advances a queued run to running and then to the variant's finished outcome. */
export function advanceSync(slot: ProviderSlot, variant: string): TrackerSyncStatusDto {
  const stored = slot.sync;
  const now = seedInstant(0);
  if (variant === 'never') return emptySync();
  if (variant === 'queued') return { ...stored, state: 'queued', trigger: 'manual' };
  if (variant === 'running') return { ...stored, state: 'running', trigger: 'manual' };
  if (stored.state === 'queued') {
    slot.sync = { ...stored, state: 'running', trigger: stored.trigger ?? 'manual' };
    return slot.sync;
  }
  if (stored.state === 'running' || variant !== 'ok') {
    const finished =
      variant === 'ok'
        ? finishedSync(stored, 'completed', now)
        : finishedSync(stored, variant, now);
    slot.sync = finished;
    return finished;
  }
  return stored;
}

export function emptySync(): TrackerSyncStatusDto {
  return {
    state: 'idle',
    trigger: null,
    next_sync_at: null,
    last_finished_at: null,
    last_completed_at: null,
    last_outcome: null,
    last_reason: null,
    last_counts: {
      read: 0,
      created: 0,
      updated: 0,
      unchanged: 0,
      items_only: 0,
      skipped: 0,
      removed: 0,
    },
  };
}
