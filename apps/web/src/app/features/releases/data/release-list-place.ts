/** The page of the release list a history entry was showing. */
export interface ListPlace {
  readonly page: number;
  readonly pageSize: number;
  /** Cursor of every page up to `page`, index = page - 1. */
  readonly cursors: readonly (string | null)[];
}

/** The place kept in `state` for `projectId`; history state is untrusted, so anything else is null. */
export function listPlaceOf(
  state: unknown,
  projectId: string,
  pageSizes: readonly number[],
): ListPlace | null {
  if (typeof state !== 'object' || state === null || !('releaseList' in state)) return null;
  const kept = state.releaseList as Partial<ListPlace & { projectId: string }> | null;
  if (kept?.projectId !== projectId) return null;
  const { page, pageSize, cursors } = kept;
  if (typeof page !== 'number' || !Number.isInteger(page) || page < 1) return null;
  if (typeof pageSize !== 'number' || !pageSizes.includes(pageSize)) return null;
  if (!Array.isArray(cursors) || cursors.length < page) return null;
  const readable = cursors.every((cursor) => cursor === null || typeof cursor === 'string');
  return readable ? { page, pageSize, cursors } : null;
}
