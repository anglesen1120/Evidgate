import type { AuthoringGenerationDataService } from '../../../core/data/authoring-generation-data.service';
import { isApiRequestError } from '../../../core/http/api-error';
import type { ReviewDraft } from './generation-review.store';

export type MutableDraft = { -readonly [K in keyof ReviewDraft]: ReviewDraft[K] };

type DraftReader = Pick<AuthoringGenerationDataService, 'listChecklistItems' | 'readManualCase'>;

/** Most case reads in flight at once. */
const CASE_READ_CONCURRENCY = 5;

/** Fills checklist drafts from the list; accepted items are active by now and only named. */
export async function readChecklistDrafts(
  data: DraftReader,
  projectId: string,
  drafts: MutableDraft[],
  of: 'pending' | 'accepted',
  signal: AbortSignal,
  generationId: string,
): Promise<void> {
  const targets = drafts.filter(
    (draft) => draft.readiness === of && draft.entityKind === 'checklist_item',
  );
  if (targets.length === 0) return;
  const wanted = new Set(targets.map((draft) => draft.entityId));
  try {
    const read = await data.listChecklistItems(
      projectId,
      { state: of === 'pending' ? 'draft' : 'active', generationId, wanted },
      signal,
    );
    const byId = new Map(read.items.map((item) => [item.item_id, item]));
    for (const draft of targets) {
      const item = byId.get(draft.entityId);
      if (item !== undefined) {
        draft.title = item.title;
        draft.description = item.description;
        draft.priority = item.priority;
      }
      if (of === 'accepted') continue;
      if (item === undefined) {
        draft.readiness = read.complete ? 'version_moved' : 'read_failed';
      } else {
        draft.readiness = item.version === draft.versionNo ? 'ready' : 'version_moved';
      }
    }
  } catch (error) {
    if (signal.aborted || !isApiRequestError(error)) throw error;
    if (of === 'accepted') return;
    for (const draft of targets) draft.readiness = 'read_failed';
  }
}

/** Reads each generated case so it can be read in full before it is accepted. */
export async function readCaseDrafts(
  data: DraftReader,
  projectId: string,
  drafts: MutableDraft[],
  signal: AbortSignal,
): Promise<void> {
  const targets = drafts.filter(
    (draft) =>
      (draft.readiness === 'pending' || draft.readiness === 'accepted') &&
      draft.entityKind === 'manual_test_case',
  );
  // The readers share one iterator, so each case is taken once.
  const queue = targets.values();
  const reader = async (): Promise<void> => {
    for (const draft of queue) {
      if (signal.aborted) return;
      await readCaseDraft(data, projectId, draft, signal);
    }
  };
  await Promise.all(
    Array.from({ length: Math.min(CASE_READ_CONCURRENCY, targets.length) }, reader),
  );
}

async function readCaseDraft(
  data: DraftReader,
  projectId: string,
  draft: MutableDraft,
  signal: AbortSignal,
): Promise<void> {
  try {
    const read = await data.readManualCase(projectId, draft.entityId, signal);
    if (signal.aborted) return;
    draft.code = read.code;
    draft.title = read.title;
    draft.priority = read.priority;
    draft.precondition = read.precondition;
    draft.steps = read.steps;
    if (draft.readiness === 'accepted') return;
    draft.readiness =
      read.state === 'draft' && read.version === draft.versionNo ? 'ready' : 'version_moved';
  } catch (error) {
    if (signal.aborted) return;
    if (!isApiRequestError(error)) throw error;
    if (draft.readiness === 'accepted') return;
    draft.readiness = error.error.kind === 'not_found' ? 'version_moved' : 'read_failed';
  }
}
