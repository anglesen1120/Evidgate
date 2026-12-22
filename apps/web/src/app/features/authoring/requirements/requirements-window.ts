import { computed, linkedSignal, type Signal, type WritableSignal } from '@angular/core';
import type { CursorList } from '@evidgate/sdk';
import type { ApiError } from '../../../core/http/api-error';
import { retainKeysetRows } from '../../../shared/keyset-retention';
import { takeKeysetPage } from '../../../shared/keyset-walk';
import { localRequirementError } from '../../../core/data/requirements-data.service';

export type KeysetPage<Row> = Pick<CursorList, 'next_cursor'> & {
  readonly items: readonly Row[];
};
/** The rows one keyset walk has shown so far, bounded by the retention cap. */
export interface KeysetWindow<Row> {
  readonly rows: readonly Row[];
  readonly nextCursor: string | null;
  readonly capped: boolean;
}
export type WindowStep<Row> =
  | { readonly outcome: 'refused'; readonly error: ApiError }
  | { readonly outcome: 'advanced'; readonly window: KeysetWindow<Row> };

const EMPTY: KeysetWindow<never> = { rows: [], nextCursor: null, capped: false };
const REFUSALS = {
  cursorRepeated: localRequirementError('cursor_repeated'),
  pageWithoutNewRows: localRequirementError('page_without_new_rows'),
};

function windowOf<Row>(page: KeysetPage<Row>, cap: number): KeysetWindow<Row> {
  const kept = retainKeysetRows(page.items, page.next_cursor, cap);
  return { rows: kept.rows, nextCursor: kept.nextCursor, capped: kept.capped };
}

/**
 * The window follows the first page of a walk. A refresh that fails keeps the rows already shown
 * for the same key; a different key starts empty so another requirement's rows never linger.
 */
export function keysetWindow<Row>(args: {
  readonly key: Signal<string | undefined>;
  readonly first: Signal<KeysetPage<Row> | undefined>;
  readonly cap: number;
}): WritableSignal<KeysetWindow<Row>> {
  const source = computed(() => ({ key: args.key(), page: args.first() }), {
    equal: (a, b) => a.key === b.key && a.page === b.page,
  });
  return linkedSignal<
    { key: string | undefined; page: KeysetPage<Row> | undefined },
    KeysetWindow<Row>
  >({
    source,
    computation: (next, previous) => {
      if (next.page) return windowOf(next.page, args.cap);
      return previous && previous.source.key === next.key ? previous.value : EMPTY;
    },
  });
}

/** Folds a follow-up page into the window; a repeated cursor or an empty promise is refused. */
export function advanceWindow<Row>(
  current: KeysetWindow<Row>,
  cursor: string,
  page: KeysetPage<Row>,
  keyOf: (row: Row) => string,
  cap: number,
): WindowStep<Row> {
  const step = takeKeysetPage({
    cursor,
    items: page.items,
    nextCursor: page.next_cursor,
    seen: new Set(current.rows.map(keyOf)),
    keyOf,
    refusals: REFUSALS,
  });
  if (step.outcome === 'refused') return { outcome: 'refused', error: step.error };
  const kept = retainKeysetRows([...current.rows, ...step.fresh], step.nextCursor, cap);
  return {
    outcome: 'advanced',
    window: { rows: kept.rows, nextCursor: kept.nextCursor, capped: kept.capped },
  };
}
