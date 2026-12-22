// The closed reason sets the tracker pages translate. The server sends a fixed category, never
// provider text; a value outside the set (a newer server) is not an error, so the page falls back
// to one generic sentence instead of showing the raw code.

/** `last_reason` of a sync run, plus `skipped_items` on an outcome that still completed. */
export const TRACKER_SYNC_REASONS = [
  'throttled',
  'deadline',
  'item_cap',
  'unavailable',
  'unauthorized',
  'forbidden',
  'needs_reauth',
  'disconnected',
  'selection_changed',
  'superseded',
  'conflict',
  'resource_not_offered',
  'invalid_filter',
  'invalid_cursor',
  'invalid_response',
  'parent_overflow',
  'failed',
  'skipped_items',
] as const;

export type TrackerSyncReason = (typeof TRACKER_SYNC_REASONS)[number];

/** Why an import page stopped early; `parent_overflow` is the one that carries no cursor. */
export const TRACKER_IMPORT_STOP_REASONS = [
  'item_cap',
  'throttled',
  'deadline',
  'unavailable',
  'unauthorized',
  'parent_overflow',
] as const;

export type TrackerImportStopReason = (typeof TRACKER_IMPORT_STOP_REASONS)[number];

/** The sync reason when it is one the page has a sentence for, else null (show the generic one). */
export function knownSyncReason(value: string | null): TrackerSyncReason | null {
  return TRACKER_SYNC_REASONS.find((reason) => reason === value) ?? null;
}
