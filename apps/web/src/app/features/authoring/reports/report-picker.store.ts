import { computed, inject } from '@angular/core';
import {
  patchState,
  signalStore,
  withComputed,
  withHooks,
  withMethods,
  withProps,
  withState,
} from '@ngrx/signals';
import type { NodeDto, RequirementListItemDto } from '@evidgate/sdk';
import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { isApiRequestError, type ApiError } from '../../../core/http/api-error';
import { RETAINED_ROWS_CAP, retainKeysetRows } from '../../../shared/keyset-retention';
import { AuthoringDataService } from '../authoring-data.service';
import { EMPTY_NODE_PAGE, readyNodePage, type AuthoringNodePage } from '../authoring-tree-page';
import { advanceWindow, type KeysetWindow } from '../requirements/requirements-window';
import type { BuilderScope } from './report-builder.model';
import { nodeItems, requirementItems, topMostNodes } from './report-picker-items';

/** The key of the root branch in the node branches. */
export const ROOT_BRANCH = '';
const REQUIREMENT_PAGE = 100;

export type BlockedKind = 'forbidden' | 'not_found';
export const blockedKind = (error: ApiError): BlockedKind | null =>
  error.kind === 'forbidden' || error.kind === 'not_found' ? error.kind : null;

interface PickerState {
  readonly projectId: string | null;
  readonly branches: Readonly<Record<string, AuthoringNodePage>>;
  readonly expandedNodes: readonly string[];
  readonly nodeSelection: readonly string[];
  readonly requirements: KeysetWindow<RequirementListItemDto>;
  readonly requirementsStatus: 'idle' | 'loading' | 'ready' | 'error';
  readonly moreError: boolean;
  readonly loadingMore: boolean;
  readonly expandedRequirements: readonly string[];
  readonly requirementSelection: readonly string[];
  readonly filter: string;
  readonly denied: BlockedKind | null;
}

const EMPTY_STATE: PickerState = {
  projectId: null,
  branches: {},
  expandedNodes: [],
  nodeSelection: [],
  requirements: { rows: [], nextCursor: null, capped: false },
  requirementsStatus: 'idle',
  moreError: false,
  loadingMore: false,
  expandedRequirements: [],
  requirementSelection: [],
  filter: '',
  denied: null,
};

const toggled = (list: readonly string[], id: string, on: boolean): readonly string[] =>
  on ? [...list.filter((entry) => entry !== id), id] : list.filter((entry) => entry !== id);

/** Lazy rows and both scopes' selections; a selection survives collapse, filter and more rows. */
export const ReportPickerStore = signalStore(
  withState(EMPTY_STATE),
  withProps(() => ({
    nodeData: inject(AuthoringDataService),
    requirementData: inject(RequirementsDataService),
    cap: inject(RETAINED_ROWS_CAP),
    // One controller per scope, so reloading one list never cancels the other's read.
    io: { feature_nodes: new AbortController(), requirements: new AbortController() },
  })),
  withComputed((store) => {
    const nodeIds = computed(() => topMostNodes(store.branches(), store.nodeSelection()));
    return {
      nodeIds,
      nodeItems: computed(() =>
        nodeItems(store.branches(), store.expandedNodes(), store.nodeSelection()),
      ),
      requirementItems: computed(() =>
        requirementItems(
          store.requirements().rows,
          store.expandedRequirements(),
          store.requirementSelection(),
          store.filter(),
        ),
      ),
    };
  }),
  withMethods((store) => {
    const fail = (error: unknown): ApiError | null => {
      if (!isApiRequestError(error)) throw error;
      const denied = blockedKind(error.error);
      if (denied) patchState(store, { denied });
      return error.error;
    };
    const setBranch = (key: string, page: AuthoringNodePage): void =>
      patchState(store, { branches: { ...store.branches(), [key]: page } });

    async function loadNodes(key: string): Promise<void> {
      const projectId = store.projectId();
      const page = store.branches()[key] ?? EMPTY_NODE_PAGE;
      if (!projectId || page.status === 'loading' || page.status === 'capped') return;
      const { signal } = store.io.feature_nodes;
      const cursor = page.items.length > 0 ? page.nextCursor : null;
      setBranch(key, branchPage(page, 'loading', null));
      try {
        const read = { ...(key ? { parentId: key } : {}), ...(cursor ? { cursor } : {}) };
        const next = await store.nodeData.listTree(projectId, read, signal);
        if (signal.aborted) return;
        const known = new Set(cursor ? page.items.map((node) => node.node_id) : []);
        const fresh: NodeDto[] = next.items.filter((node) => !known.has(node.node_id));
        const items = cursor ? [...page.items, ...fresh] : fresh;
        const nextCursor = next.next_cursor === cursor ? null : next.next_cursor;
        setBranch(key, readyNodePage(items, nextCursor, store.cap));
      } catch (error) {
        if (signal.aborted) return;
        const failure = fail(error);
        setBranch(key, branchPage(page, 'error', failure));
      }
    }

    async function loadRequirements(): Promise<void> {
      const projectId = store.projectId();
      if (!projectId || store.requirementsStatus() === 'loading') return;
      const { signal } = store.io.requirements;
      patchState(store, { requirementsStatus: 'loading' });
      try {
        const query = { limit: REQUIREMENT_PAGE };
        const page = await store.requirementData.listRequirements(projectId, query, signal);
        if (signal.aborted) return;
        patchState(store, {
          requirements: retainKeysetRows(page.items, page.next_cursor, store.cap),
          requirementsStatus: 'ready',
        });
      } catch (error) {
        if (signal.aborted) return;
        fail(error);
        patchState(store, { requirementsStatus: 'error' });
      }
    }

    async function moreRequirements(): Promise<void> {
      const projectId = store.projectId();
      const current = store.requirements();
      const cursor = current.nextCursor;
      if (!projectId || cursor === null || store.loadingMore()) return;
      const { signal } = store.io.requirements;
      patchState(store, { loadingMore: true, moreError: false });
      try {
        const query = { cursor, limit: REQUIREMENT_PAGE };
        const page = await store.requirementData.listRequirements(projectId, query, signal);
        if (signal.aborted) return;
        const step = advanceWindow(current, cursor, page, (row) => row.requirement_id, store.cap);
        if (step.outcome === 'refused') patchState(store, { moreError: true });
        else patchState(store, { requirements: step.window });
      } catch (error) {
        if (signal.aborted) return;
        fail(error);
        patchState(store, { moreError: true });
      } finally {
        if (!signal.aborted) patchState(store, { loadingMore: false });
      }
    }

    const cancel = (scope: BuilderScope): void => {
      store.io[scope].abort();
      store.io[scope] = new AbortController();
    };

    const reset = (projectId: string | null): void => {
      cancel('feature_nodes');
      cancel('requirements');
      patchState(store, { ...EMPTY_STATE, projectId });
    };

    return {
      loadNodes,
      loadRequirements,
      moreRequirements,
      open(projectId: string): void {
        if (store.projectId() !== projectId) reset(projectId);
      },
      close(): void {
        reset(null);
      },
      /** Loads the first rows of a scope once; a scope that was loaded keeps its rows. */
      ensure(scope: BuilderScope): void {
        if (scope === 'requirements') {
          if (store.requirementsStatus() === 'idle') void loadRequirements();
        } else if (!store.branches()[ROOT_BRANCH]) void loadNodes(ROOT_BRANCH);
      },
      toggleNode(id: string, checked: boolean): void {
        patchState(store, { nodeSelection: toggled(store.nodeSelection(), id, checked) });
      },
      toggleRequirement(id: string, checked: boolean): void {
        patchState(store, {
          requirementSelection: toggled(store.requirementSelection(), id, checked),
        });
      },
      expandNode(id: string): void {
        const open = !store.expandedNodes().includes(id);
        patchState(store, { expandedNodes: toggled(store.expandedNodes(), id, open) });
        const branch = store.branches()[id];
        if (open && (!branch || branch.status === 'error')) void loadNodes(id);
      },
      expandRequirement(id: string): void {
        const open = !store.expandedRequirements().includes(id);
        patchState(store, {
          expandedRequirements: toggled(store.expandedRequirements(), id, open),
        });
      },
      setFilter(filter: string): void {
        patchState(store, { filter });
      },
      selection(scope: BuilderScope): readonly string[] {
        return scope === 'requirements' ? store.requirementSelection() : store.nodeIds();
      },
      clear(scope: BuilderScope): void {
        patchState(
          store,
          scope === 'requirements' ? { requirementSelection: [] } : { nodeSelection: [] },
        );
      },
      /** The server no longer knows a selected item: drop the selection and read the list again. */
      reload(scope: BuilderScope): void {
        cancel(scope);
        if (scope === 'requirements') {
          patchState(store, {
            requirementSelection: [],
            requirementsStatus: 'idle',
            loadingMore: false,
            moreError: false,
          });
          void loadRequirements();
          return;
        }
        patchState(store, { nodeSelection: [], branches: {}, expandedNodes: [] });
        void loadNodes(ROOT_BRANCH);
      },
    };
  }),
  withHooks({
    onDestroy: (store) => {
      store.io.feature_nodes.abort();
      store.io.requirements.abort();
    },
  }),
);

/** Keeps the loaded rows and cursor while a branch is loading or has failed. */
function branchPage(
  page: AuthoringNodePage,
  status: 'loading' | 'error',
  error: ApiError | null,
): AuthoringNodePage {
  return { items: page.items, nextCursor: page.nextCursor, status, error };
}
