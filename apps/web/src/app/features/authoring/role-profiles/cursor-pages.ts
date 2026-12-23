import { computed, linkedSignal, resource, type Signal } from '@angular/core';
import type { RoleProfileListResponse } from '@evidgate/sdk';

import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { ROLE_PROFILE_PAGE_SIZE } from './role-profiles.model';

type Page<T> = Pick<RoleProfileListResponse, 'next_cursor'> & { readonly items: readonly T[] };

interface PageSource<S, T> {
  readonly scope: Signal<S | undefined>;
  readonly load: (
    scope: S,
    cursor: string | undefined,
    size: number,
    signal: AbortSignal,
  ) => Promise<Page<T>>;
}

interface Target {
  readonly page: number;
  readonly cursors: readonly (string | undefined)[];
  readonly size: number;
}

function firstTarget(size: number = ROLE_PROFILE_PAGE_SIZE): Target {
  return { page: 1, cursors: [undefined], size };
}

/** Refusals that take away what the reader was already shown. */
function withdraws(failure: ApiError): boolean {
  return (
    failure.kind === 'forbidden' ||
    failure.kind === 'not_found' ||
    failure.kind === 'unauthenticated'
  );
}

/**
 * One server keyset walk shown a page at a time: the previous page stays during a fetch and a
 * transient failure, and a repeated cursor stops the walk. Call from an injection context.
 */
export function createCursorPages<S, T>(source: PageSource<S, T>) {
  const target = linkedSignal({ source: source.scope, computation: () => firstTarget() });
  const pages = resource({
    params: () => {
      const scope = source.scope();
      return scope ? { scope, ...target() } : undefined;
    },
    loader: ({ params, abortSignal }) =>
      source.load(params.scope, params.cursors[params.page - 1], params.size, abortSignal),
  });
  const error = computed(() => {
    const failure = pages.error();
    return isApiRequestError(failure) ? failure.error : null;
  });
  const current = linkedSignal<
    { scope: S | undefined; loaded: Page<T> | undefined; failure: ApiError | null },
    Page<T> | undefined
  >({
    source: () => ({
      scope: source.scope(),
      loaded: pages.hasValue() ? pages.value() : undefined,
      failure: error(),
    }),
    computation: (now, previous) => {
      if (now.loaded) return now.loaded;
      if (now.failure && withdraws(now.failure)) return undefined;
      return previous && previous.source.scope === now.scope ? previous.value : undefined;
    },
  });
  const cycle = computed(() => {
    const next = current()?.next_cursor;
    return !!next && target().cursors.slice(0, target().page).includes(next);
  });
  return {
    rows: computed(() => current()?.items ?? []),
    loaded: computed(() => current() !== undefined),
    error,
    cycle,
    busy: pages.isLoading,
    page: computed(() => target().page),
    pageSize: computed(() => target().size),
    hasNext: computed(() => !!current()?.next_cursor && !cycle()),
    next(): void {
      const cursor = current()?.next_cursor;
      if (!cursor || pages.isLoading() || cycle()) return;
      target.update(({ page, cursors, size }) => ({
        page: page + 1,
        cursors: [...cursors.slice(0, page), cursor],
        size,
      }));
    },
    previous(): void {
      target.update((now) => (now.page > 1 ? { ...now, page: now.page - 1 } : now));
    },
    setSize(size: number): void {
      target.set(firstTarget(size));
    },
    reload(): void {
      pages.reload();
    },
  };
}
