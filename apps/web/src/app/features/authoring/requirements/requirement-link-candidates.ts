import type { ChecklistItemDto, ManualCaseListItemDto } from '@evidgate/sdk';

import type { AuthoringDataService } from '../authoring-data.service';

export type LinkTargetKind = 'item' | 'case';

export interface CandidateRow {
  readonly id: string;
  readonly code: string | null;
  readonly title: string;
}

export interface CandidatePage {
  readonly rows: readonly CandidateRow[];
  readonly next: string | null;
}

export interface CandidateQuery {
  readonly projectId: string;
  readonly kind: LinkTargetKind;
  readonly term: string;
  readonly cursor: string | null;
}

/** One page of targets; the checklist list has no server search, so its titles are filtered here. */
export async function loadCandidates(
  authoring: AuthoringDataService,
  { projectId, kind, term, cursor }: CandidateQuery,
  signal: AbortSignal,
): Promise<CandidatePage> {
  const page = cursor ? { cursor } : {};
  if (kind === 'item') {
    const response = await authoring.listChecklistItems(
      projectId,
      { state: 'active', ...page },
      signal,
    );
    const needle = term.toLocaleLowerCase();
    return {
      rows: response.items
        .filter((item: ChecklistItemDto) => item.title.toLocaleLowerCase().includes(needle))
        .map((item) => ({ id: item.item_id, code: null, title: item.title })),
      next: response.next_cursor,
    };
  }
  const response = await authoring.listManualCases(
    projectId,
    { ...(term ? { q: term } : {}), ...page },
    signal,
  );
  return {
    rows: response.items.map((item: ManualCaseListItemDto) => ({
      id: item.case_id,
      code: item.code,
      title: item.title,
    })),
    next: response.next_cursor,
  };
}
