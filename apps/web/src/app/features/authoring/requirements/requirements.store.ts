import { computed, inject, resource } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type { RequirementListItemDto } from '@evidgate/sdk';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { RETAINED_ROWS_CAP } from '../../../shared/keyset-retention';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { flattenRequirements } from './requirements-hierarchy';
import { RequirementsRoute } from './requirements-route';
import { advanceWindow, keysetWindow } from './requirements-window';
import {
  REQUIREMENTS_PAGE_SIZE,
  REQUIREMENTS_PAGE_SIZES,
  type RequirementBrowseView,
  type RequirementKind,
} from './requirements.model';

const rowKey = (row: RequirementListItemDto): string => row.requirement_id;

/** The loaded requirement list, its filter and its hierarchy; deeper pages are fetched on demand. */
export const RequirementsStore = signalStore(
  withState({
    pageSize: REQUIREMENTS_PAGE_SIZE,
    search: '',
    kindFilter: 'all',
    expanded: [] as readonly string[],
    loadingMore: false,
    moreError: null as ApiError | null,
  }),
  // Kept with the filters so coming back to the list keeps the chosen view.
  withState<{ view: RequirementBrowseView }>({ view: 'list' }),
  withProps(() => ({
    data: inject(RequirementsDataService),
    route: inject(RequirementsRoute),
    cap: inject(RETAINED_ROWS_CAP),
  })),
  withProps((store) => {
    const first = resource({
      params: computed(() => {
        const scope = store.route.scope();
        return scope ? { projectId: scope.projectId, limit: store.pageSize() } : undefined;
      }),
      loader: ({ params, abortSignal }) =>
        store.data.listRequirements(params.projectId, { limit: params.limit }, abortSignal),
    });
    const loaded = computed(() => (first.hasValue() ? first.value() : undefined));
    const window = keysetWindow({
      key: computed(() => {
        const scope = store.route.scope();
        return scope ? `${scope.orgId}/${scope.projectId}` : undefined;
      }),
      first: loaded,
      cap: store.cap,
    });
    return { first, window };
  }),
  withComputed((store) => {
    const rows = computed(() => store.window().rows);
    const filtering = computed(() => store.search().trim() !== '' || store.kindFilter() !== 'all');
    return {
      rows,
      nextCursor: computed(() => store.window().nextCursor),
      capped: computed(() => store.window().capped),
      hasMore: computed(() => store.window().nextCursor !== null),
      status: computed(() => {
        if (!store.route.scope()) return 'idle' as const;
        if (store.first.error() && rows().length === 0) return 'error' as const;
        return store.first.isLoading() && rows().length === 0
          ? ('loading' as const)
          : ('ready' as const);
      }),
      error: computed<ApiError | null>(() => {
        const failure = store.first.error();
        return isApiRequestError(failure) ? failure.error : null;
      }),
      // Rows stay on screen when a refresh fails; the page says they may be out of date.
      readStale: computed(() => !!store.first.error() && rows().length > 0),
      filtering,
      visibleRows: computed(() => {
        const needle = store.search().trim().toLocaleLowerCase();
        const kind = store.kindFilter();
        return rows().filter(
          (row) =>
            (kind === 'all' || row.kind === kind) &&
            (needle === '' ||
              row.title.toLocaleLowerCase().includes(needle) ||
              row.requirement_id.toLocaleLowerCase().includes(needle) ||
              (row.external_ref ?? '').toLocaleLowerCase().includes(needle)),
        );
      }),
      treeRows: computed(() => flattenRequirements(rows(), new Set(store.expanded()))),
      canWrite: computed(() => store.route.canWrite()),
    };
  }),
  withMethods((store) => ({
    setPageSize(pageSize: number): void {
      if (REQUIREMENTS_PAGE_SIZES.includes(pageSize)) patchState(store, { pageSize });
    },
    setSearch(search: string): void {
      patchState(store, { search });
    },
    setKindFilter(kindFilter: RequirementKind | 'all'): void {
      patchState(store, { kindFilter });
    },
    setView(view: RequirementBrowseView): void {
      patchState(store, { view });
    },
    toggleExpanded(id: string): void {
      const open = store.expanded();
      patchState(store, {
        expanded: open.includes(id) ? open.filter((entry) => entry !== id) : [...open, id],
      });
    },
    reload(): void {
      store.first.reload();
    },
    /** A write elsewhere in the workspace changed a row: read the first page again. */
    noteChanged(): void {
      store.first.reload();
    },
    async loadMore(): Promise<void> {
      const scope = store.route.scope();
      const current = store.window();
      const cursor = current.nextCursor;
      if (!scope || cursor === null || store.loadingMore() || store.first.isLoading()) return;
      patchState(store, { loadingMore: true, moreError: null });
      try {
        const page = await store.data.listRequirements(scope.projectId, {
          cursor,
          limit: store.pageSize(),
        });
        if (store.window() !== current) return;
        const step = advanceWindow(current, cursor, page, rowKey, store.cap);
        if (step.outcome === 'refused') patchState(store, { moreError: step.error });
        else store.window.set(step.window);
      } catch (error) {
        if (!isApiRequestError(error)) throw error;
        if (store.window() === current) patchState(store, { moreError: error.error });
      } finally {
        patchState(store, { loadingMore: false });
      }
    },
  })),
);
