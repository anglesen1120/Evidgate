import type { AuthoringChangeListItem } from '@evidgate/sdk';
import type { ApiError } from '../../../core/http/api-error';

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
