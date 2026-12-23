import type { AuthoringChangeListItem } from '@evidgate/sdk';
import type { ApiError } from '../../../core/http/api-error';
import { PENDING_COPY } from './pending-changes.copy';
import { PENDING_UI } from './pending-changes.ui-copy';

/** What a refused apply says about each change, keyed by change id. */
export type ChangeRefusals = Readonly<Record<string, readonly string[]>>;

export const NO_REFUSALS: ChangeRefusals = {};

function sentence(reason: string): string {
  switch (reason) {
    case 'payload_invalid':
      return $localize`:@@authoring.pending-changes.refused-payload:A case or value this change names no longer fits. Discard the change and queue it again.`;
    case 'change_not_pending':
      return $localize`:@@authoring.pending-changes.refused-not-pending:This change is no longer queued. Reload the queue.`;
    case 'target_retired':
      return $localize`:@@authoring.pending-changes.refused-retired:This change writes a retired item or case.`;
    case 'item_has_cases':
      return $localize`:@@authoring.pending-changes.refused-has-cases:An item this change removes still has live cases. Move or retire them first.`;
    default:
      return $localize`:@@authoring.pending-changes.refused-other:The server refused this change: ${reason}:reason:.`;
  }
}

/** The reasons that mean something else while queueing than while applying; the rest are shared. */
function queueSentence(path: string, reason: string): string {
  if (path === '/reason') return PENDING_UI.reasonRejected;
  switch (reason) {
    case 'change_already_pending':
      return PENDING_COPY.duplicatePending;
    case 'payload_invalid':
      return $localize`:@@authoring.pending-changes.queue-refused-payload:A value in this change is not accepted. Check what you entered and queue it again.`;
    case 'target_deleted':
      return $localize`:@@authoring.pending-changes.queue-refused-deleted:An item this change names was deleted. Cancel and reload before queueing again.`;
    case 'comment_body_invalid':
      return $localize`:@@authoring.pending-changes.queue-refused-comment:A comment needs 1 to 2,000 characters.`;
    case 'merge_sources_min':
      return $localize`:@@authoring.pending-changes.merge-too-few:Choose at least one other item to merge.`;
    case 'merge_sources_max':
      return $localize`:@@authoring.pending-changes.merge-too-many:Merge no more than 50 items at once.`;
    case 'survivor_not_in_sources':
      return $localize`:@@authoring.pending-changes.queue-refused-survivor:The surviving item must be one of the merged items.`;
    case 'split_items_min':
    case 'split_items_max':
      return $localize`:@@authoring.pending-changes.queue-refused-split:A split needs 2 to 20 new items.`;
    default:
      return sentence(reason);
  }
}

/**
 * A refused queue request in the reader's language. Without details only the failure's own message
 * says what happened; the pending limit needs no detail line.
 */
export function queueRefusal(error: ApiError): {
  readonly title: string;
  readonly lines: readonly string[];
} {
  const full =
    error.code === 'quota_exceeded' ||
    error.details.some((detail) => detail.reason === 'pending_limit_reached');
  if (full) return { title: PENDING_UI.quota, lines: [] };
  if (error.details.length === 0) return { title: error.message, lines: [] };
  const lines = error.details.map((detail) => queueSentence(detail.path ?? '', detail.reason));
  return { title: PENDING_COPY.queueFailed, lines: [...new Set(lines)] };
}

function writesItem(row: AuthoringChangeListItem, itemId: string): boolean {
  const sources = row.payload['source_item_ids'];
  return row.target_id === itemId || (Array.isArray(sources) && sources.includes(itemId));
}

/**
 * Attributes refusal details to the submitted changes: a `/change_ids/{i}` path names the change,
 * a bare item id names every submitted change that writes that item.
 */
export function changeRefusals(
  error: ApiError,
  ids: readonly string[],
  rows: readonly AuthoringChangeListItem[],
): ChangeRefusals {
  const refused: Record<string, string[]> = {};
  for (const { path, reason } of error.details) {
    if (!path) continue;
    const position = /^\/change_ids\/(\d+)$/.exec(path)?.[1];
    const named =
      position === undefined
        ? rows.filter((row) => writesItem(row, path)).map((row) => row.change_id)
        : ids.slice(Number(position), Number(position) + 1);
    for (const id of named) (refused[id] ??= []).push(sentence(reason));
  }
  return refused;
}
