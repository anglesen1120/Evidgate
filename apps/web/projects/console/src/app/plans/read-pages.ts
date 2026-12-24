// Walks a keyset list to its end for the lists a form needs whole.

import { ApiRequestError } from '@web/core/http/api-error';
import { type KeysetStep, takeKeysetPage } from '@web/shared/keyset-walk';

import { unreadableAnswer } from '../api/operator-api';

export interface Page<Row> {
  readonly items: readonly Row[];
  readonly nextCursor: string | null;
}

/** Both ways a list can fail to advance mean the same to this screen: the answer cannot be read. */
export function pageRefusals() {
  const unreadable = unreadableAnswer(200);
  return { cursorRepeated: unreadable, pageWithoutNewRows: unreadable };
}

/** `enough` ends the walk early, once no later page can hold a row the caller wants. */
export async function readAllPages<Row>(
  read: (cursor: string | null) => Promise<Page<Row>>,
  keyOf: (row: Row) => string,
  enough: (items: readonly Row[]) => boolean = () => false,
): Promise<Row[]> {
  const rows: Row[] = [];
  let cursor: string | null = null;
  let seen: ReadonlySet<string> = new Set();
  do {
    const page: Page<Row> = await read(cursor);
    const step: KeysetStep<Row, string> = takeKeysetPage({
      cursor,
      items: page.items,
      nextCursor: page.nextCursor,
      seen,
      keyOf,
      refusals: pageRefusals(),
    });
    if (step.outcome === 'refused') throw new ApiRequestError(step.error);
    rows.push(...step.fresh);
    seen = step.seen;
    cursor = enough(page.items) ? null : step.nextCursor;
  } while (cursor !== null);
  return rows;
}

export const pageQuery = (limit: number, cursor: string | null): string =>
  `?limit=${limit}${cursor === null ? '' : `&cursor=${encodeURIComponent(cursor)}`}`;
