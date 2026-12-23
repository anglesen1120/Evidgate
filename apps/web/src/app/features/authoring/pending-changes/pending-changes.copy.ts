import type { AuthoringChangeListItem } from '@evidgate/sdk';
import type { ApiError } from '../../../core/http/api-error';

export const PENDING_COPY = {
  title: $localize`:@@authoring.pending-changes.title:Pending changes`,
  description: $localize`:@@authoring.pending-changes.description:Review the queued changes and apply the confirmed set as one batch. There is no per-row apply and no partial success.`,
  back: $localize`:@@authoring.pending-changes.back:Back to feature tree`,
  queueTitle: $localize`:@@authoring.pending-changes.queue-title:Queued changes`,
  queueScope: $localize`:@@authoring.pending-changes.queue-scope:Loaded pending changes`,
  selectAll: $localize`:@@authoring.pending-changes.select-all:Select every loaded change`,
  clearSelection: $localize`:@@authoring.pending-changes.clear-selection:Clear the selection`,
  selectionSummary: $localize`:@@authoring.pending-changes.selection-summary:Selected changes`,
  reasonLabel: $localize`:@@authoring.pending-changes.reason-label:Batch reason`,
  reasonHint: $localize`:@@authoring.pending-changes.reason-sent-hint:Optional, up to 500 characters. Sent with the apply request and stored on every version the batch writes.`,
  reasonUnset: $localize`:@@authoring.pending-changes.reason-unset:Not set`,
  applyAction: $localize`:@@authoring.pending-changes.apply-action:Apply all changes as one atomic batch`,
  applyConfirmTitle: $localize`:@@authoring.pending-changes.apply-confirm-title:Apply the selected changes?`,
  applyConfirmBody: $localize`:@@authoring.pending-changes.apply-confirm-body:Every selected pending change is applied in one transaction. Nothing is applied if the batch is stale.`,
  applyConfirm: $localize`:@@authoring.pending-changes.apply-confirm:Apply changes`,
  applying: $localize`:@@authoring.pending-changes.applying:Applying the batch…`,
  refreshing: $localize`:@@authoring.pending-changes.refreshing:Refreshing the queue… Previously loaded changes remain available.`,
  cancel: $localize`:@@authoring.pending-changes.cancel:Cancel`,
  discardAction: $localize`:@@authoring.pending-changes.discard-action:Discard this change`,
  discardConfirmTitle: $localize`:@@authoring.pending-changes.discard-confirm-title:Discard this pending change?`,
  discardConfirmBody: $localize`:@@authoring.pending-changes.discard-confirm-body:Only this queued change is discarded. Every other queued change is kept.`,
  discardConfirm: $localize`:@@authoring.pending-changes.discard-confirm:Discard change`,
  receiptTitle: $localize`:@@authoring.pending-changes.receipt-title:Applied batch`,
  receiptBatch: $localize`:@@authoring.pending-changes.receipt-batch:Batch`,
  receiptCommitted: $localize`:@@authoring.pending-changes.receipt-committed:Committed`,
  receiptVersions: $localize`:@@authoring.pending-changes.receipt-versions:Written versions`,
  receiptCommentOnly: $localize`:@@authoring.pending-changes.receipt-comment-only:This batch wrote no entity version because every change was a comment.`,
  receiptLineage: $localize`:@@authoring.pending-changes.receipt-lineage:Lineage`,
  lineageFrom: $localize`:@@authoring.pending-changes.lineage-from:From item`,
  lineageTo: $localize`:@@authoring.pending-changes.lineage-to:To item`,
  conflictTitle: $localize`:@@authoring.pending-changes.conflict-title:The batch changed before it was applied`,
  conflictBody: $localize`:@@authoring.pending-changes.conflict-body:Nothing was applied. Every queued change and the local reason are kept. Reload is an explicit read; there is no automatic retry or merge.`,
  conflictReload: $localize`:@@authoring.pending-changes.conflict-reload:Reload the queue`,
  conflictClose: $localize`:@@authoring.pending-changes.conflict-close:Close`,
  readOnly: $localize`:@@authoring.pending-changes.read-only:You can read this queue but not change it. Applying and discarding need the authoring write permission.`,
  blockedStale: $localize`:@@authoring.pending-changes.blocked-stale:An affected item changed after this change was queued. Reload the queue before applying.`,
  blockedEmpty: $localize`:@@authoring.pending-changes.blocked-empty:Select at least one pending change.`,
  blockedTooMany: $localize`:@@authoring.pending-changes.blocked-too-many:One apply takes at most 200 exact changes.`,
  replaySelectionChanged: $localize`:@@authoring.pending-changes.replay-selection-changed:The earlier apply never got an answer, so its exact selection must be retried. Restore the original selection to retry it, or reload the queue to start a new batch.`,
  emptyTitle: $localize`:@@authoring.pending-changes.empty-title:No pending changes`,
  emptyBody: $localize`:@@authoring.pending-changes.empty-body:This project has no queued authoring change.`,
  notFoundTitle: $localize`:@@authoring.pending-changes.not-found-title:Project not found`,
  notFoundBody: $localize`:@@authoring.pending-changes.not-found-body:This project is unknown or not available to this account.`,
  forbiddenTitle: $localize`:@@authoring.pending-changes.forbidden-title:Authoring changes are not available`,
  forbiddenBody: $localize`:@@authoring.pending-changes.forbidden-body:This account cannot read this project's authoring changes.`,
  retryAfter: $localize`:@@authoring.pending-changes.retry-after:The server asked to wait before trying again.`,
  applyFailed: $localize`:@@authoring.pending-changes.apply-failed:The batch was not applied.`,
  discardFailed: $localize`:@@authoring.pending-changes.discard-failed:The change was not discarded.`,
  queueFailed: $localize`:@@authoring.pending-changes.queue-failed:The change was not queued.`,
  duplicatePending: $localize`:@@authoring.pending-changes.duplicate-pending:An affected item already has a pending structural change.`,
  commentAction: $localize`:@@authoring.pending-changes.comment-action:Queue a comment`,
  deleteAction: $localize`:@@authoring.pending-changes.delete-action:Queue a delete`,
  deleteConsequence: $localize`:@@authoring.pending-changes.delete-consequence:Applying this delete removes the named target item.`,
  mergeConsequence: $localize`:@@authoring.pending-changes.merge-consequence:Applying this merge moves the cases to the surviving item and removes the other merged items.`,
  splitConsequence: $localize`:@@authoring.pending-changes.split-consequence:Applying this split creates the new items, moves the cases to them and removes the original item.`,
  caseMoveLabel: $localize`:@@authoring.pending-changes.case-move-label:Case moves`,
  mergeAction: $localize`:@@authoring.pending-changes.merge-action:Queue a merge`,
  splitAction: $localize`:@@authoring.pending-changes.split-action:Queue a split`,
  quotaExceeded: $localize`:@@authoring.pending-changes.quota-reached:The pending-change limit has been reached. Review or discard existing changes before queueing another.`,
  // Resolved per render: a module value would freeze the locale loaded at import.
  get commentLabel(): string {
    return $localize`:@@authoring.pending-changes.comment-label:Comment`;
  },
  get deleteLabel(): string {
    return $localize`:@@authoring.pending-changes.delete-label:Delete`;
  },
  get mergeLabel(): string {
    return $localize`:@@authoring.pending-changes.merge-label:Merge`;
  },
  get splitLabel(): string {
    return $localize`:@@authoring.pending-changes.split-label:Split`;
  },
  targetLabel: $localize`:@@authoring.pending-changes.target-label:Target item`,
  sourceLabel: $localize`:@@authoring.pending-changes.source-label:Merge sources`,
  survivorLabel: $localize`:@@authoring.pending-changes.survivor-label:Surviving item`,
  newItemLabel: $localize`:@@authoring.pending-changes.new-item-label:New item`,
  lineageLabel: $localize`:@@authoring.pending-changes.lineage-label:Lineage`,
  authorLabel: $localize`:@@authoring.pending-changes.author-label:Author`,
  impactUnavailable: $localize`:@@authoring.pending-changes.impact-unavailable:The affected cases and the full before/after impact are not supplied by this response.`,
  loadedScope: $localize`:@@authoring.pending-changes.loaded-scope:Loaded count, not the project total`,
} as const;

const MAX_SELECTION = 200;

export function isStale(row: AuthoringChangeListItem): boolean {
  return row.stale === true;
}

export function rowBlockedReason(row: AuthoringChangeListItem): string | null {
  return isStale(row) ? PENDING_COPY.blockedStale : null;
}

function text(value: unknown): string | null {
  return typeof value === 'string' && value.length > 0 ? value : null;
}

function uuidList(value: unknown): readonly string[] {
  return Array.isArray(value)
    ? value.filter((entry): entry is string => typeof entry === 'string')
    : [];
}

function records(value: unknown): readonly Record<string, unknown>[] {
  return Array.isArray(value)
    ? value.filter(
        (entry): entry is Record<string, unknown> => entry !== null && typeof entry === 'object',
      )
    : [];
}

export interface PendingPreview {
  readonly kindLabel: string;
  readonly targetId: string;
  readonly lines: readonly string[];
  readonly lineage: readonly string[];
}

type PreviewBody = Pick<PendingPreview, 'lines' | 'lineage'>;

function mergePreview(row: AuthoringChangeListItem, name: (id: string) => string): PreviewBody {
  const survivor = text(row.payload['survivor_item_id']);
  const sources = uuidList(row.payload['source_item_ids']);
  const listed = sources.length ? sources.map(name).join(', ') : PENDING_COPY.impactUnavailable;
  return {
    lines: [
      `${PENDING_COPY.sourceLabel}: ${listed}`,
      `${PENDING_COPY.survivorLabel}: ${survivor ? name(survivor) : PENDING_COPY.impactUnavailable}`,
    ],
    lineage:
      survivor === null
        ? []
        : sources.filter((id) => id !== survivor).map((id) => `${name(id)} → ${name(survivor)}`),
  };
}

function splitPreview(row: AuthoringChangeListItem, name: (id: string) => string): PreviewBody {
  const titles = records(row.payload['new_items']).map(
    (item, index) => text(item['title']) ?? `${PENDING_COPY.newItemLabel} ${index + 1}`,
  );
  const moves = records(row.payload['case_assignments']).map(
    (move) =>
      `${PENDING_COPY.caseMoveLabel}: ${String(move['case_id'])} → ${titles[Number(move['item_index'])] ?? ''}`,
  );
  return {
    lines: titles.length
      ? [
          ...titles.map((title, index) => `${PENDING_COPY.newItemLabel} ${index + 1}: ${title}`),
          ...moves,
        ]
      : [PENDING_COPY.impactUnavailable],
    lineage: titles.map((title) => `${name(row.target_id)} → ${title}`),
  };
}

export function operationLabel(kind: AuthoringChangeListItem['change_type']): string {
  switch (kind) {
    case 'comment':
      return PENDING_COPY.commentLabel;
    case 'delete':
      return PENDING_COPY.deleteLabel;
    case 'merge':
      return PENDING_COPY.mergeLabel;
    default:
      return PENDING_COPY.splitLabel;
  }
}

/** One queued change as plain text. Unknown payload members are never rendered as if known. */
export function pendingPreview(
  row: AuthoringChangeListItem,
  titles: Readonly<Record<string, string>>,
): PendingPreview {
  const name = (id: string): string => titles[id] ?? id;
  const body: PreviewBody =
    row.change_type === 'merge'
      ? mergePreview(row, name)
      : row.change_type === 'split'
        ? splitPreview(row, name)
        : {
            lines: [
              row.change_type === 'delete'
                ? `${PENDING_COPY.targetLabel}: ${name(row.target_id)}`
                : (text(row.payload['body']) ?? PENDING_COPY.impactUnavailable),
            ],
            lineage: [],
          };
  return { kindLabel: operationLabel(row.change_type), targetId: row.target_id, ...body };
}

/** Why the current selection cannot be applied, or null when it can. */
export function selectionBlockedReason(
  rows: readonly AuthoringChangeListItem[],
  selectedIds: readonly string[],
): string | null {
  if (selectedIds.length === 0) return PENDING_COPY.blockedEmpty;
  if (selectedIds.length > MAX_SELECTION) return PENDING_COPY.blockedTooMany;
  const selected = new Set(selectedIds);
  const chosen = rows.filter((row) => selected.has(row.change_id));
  if (chosen.length < selected.size) return PENDING_COPY.blockedEmpty;
  return chosen.some(isStale) ? PENDING_COPY.blockedStale : null;
}

/** The server text for a failed mutation, or a static sentence when the server sent none. */
export function pendingFailure(error: ApiError, fallback: string): string {
  if (error.code === 'quota_exceeded') return PENDING_COPY.quotaExceeded;
  return error.message.trim().length > 0 ? error.message : fallback;
}

export const MAX_APPLY_SELECTION = MAX_SELECTION;
