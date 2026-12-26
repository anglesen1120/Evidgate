import { computed, inject } from '@angular/core';
import { patchState, signalStore, withComputed, withMethods, withState } from '@ngrx/signals';
import type { CreateNodeRequest, NodeDto } from '@evidgate/sdk';

import { isApiRequestError, type ApiError } from '../../core/http/api-error';
import { KeyedIntent } from '../../core/http/keyed-intent';
import { createRetryAfterWait } from '../../core/http/retry';
import { NarrowMutationPolicy } from '../../shared/ui/narrow';
import { AuthoringDataService } from './authoring-data.service';
import { nodeOrderTag } from './authoring-order-tag';
import { CHILD_KIND, TREE_WRITE_COPY } from './authoring-tree-write.copy';
import { AuthoringStore } from './authoring.store';

export type TreeEdit =
  | { readonly type: 'create'; readonly parent: NodeDto | null }
  | { readonly type: 'first' }
  | { readonly type: 'rename'; readonly nodeId: string }
  | { readonly type: 'delete'; readonly nodeId: string };

/** What a finished write did, so the page can move focus, expand and announce. */
export type TreeChange =
  | {
      readonly type: 'created';
      readonly nodeId: string;
      readonly parentId: string | null;
      readonly title: string;
    }
  | { readonly type: 'renamed'; readonly nodeId: string; readonly title: string }
  | { readonly type: 'deleted'; readonly parentId: string | null; readonly title: string }
  | {
      readonly type: 'moved';
      readonly nodeId: string;
      readonly title: string;
      readonly position: number;
      readonly count: number;
    };

interface TreeWriteState {
  /** The project the open edit and the last refusal belong to. */
  readonly projectId: string | null;
  readonly edit: TreeEdit | null;
  readonly busy: boolean;
  readonly failure: ApiError | null;
  readonly blocked: string | null;
  /** The first-feature module already created, so another attempt adds only the feature. */
  readonly module: { readonly id: string; readonly title: string } | null;
  readonly lastMove: { readonly nodeId: string; readonly delta: -1 | 1 } | null;
}

const IDLE: TreeWriteState = {
  projectId: null,
  edit: null,
  busy: false,
  failure: null,
  blocked: null,
  module: null,
  lastMove: null,
};

/** Refusals that mean the rows on screen are behind the server. */
const STALE_REASONS: Readonly<Record<string, true>> = {
  parent_not_found: true,
  parent_deleted: true,
  position_taken: true,
  incomplete: true,
  not_a_sibling: true,
  node_has_children: true,
  node_has_items: true,
};

function outdated(error: ApiError): boolean {
  return (
    error.kind === 'precondition_failed' ||
    error.kind === 'not_found' ||
    error.details.some((detail) => STALE_REASONS[detail.reason] === true)
  );
}

/** Writes to the feature tree. One at a time; every one re-reads the level it changed. */
export const AuthoringTreeWriteStore = signalStore(
  withState<TreeWriteState>(IDLE),
  withMethods(
    (
      store,
      tree = inject(AuthoringStore),
      data = inject(AuthoringDataService),
      viewport = inject(NarrowMutationPolicy),
    ) => {
      const intent = new KeyedIntent();
      const wait = createRetryAfterWait();
      const find = (nodeId: string): NodeDto | null => {
        for (const page of [tree.roots(), ...Object.values(tree.children())]) {
          const node = page.items.find((item) => item.node_id === nodeId);
          if (node) return node;
        }
        const selected = tree.selectedNode();
        return selected?.node_id === nodeId ? selected : null;
      };
      /** The changed level, then the level of its parent, whose counts moved with it. */
      const refresh = async (level: string | null): Promise<void> => {
        await tree.reloadSelection();
        if (level !== null) await tree.reloadChildren(find(level)?.parent_id ?? null);
        await tree.reloadChildren(level);
      };
      const run = async (
        level: () => string | null,
        request: () => Promise<TreeChange | null>,
      ): Promise<TreeChange | null> => {
        patchState(store, { busy: true, failure: null, blocked: null });
        try {
          const change = await request();
          intent.settle(null);
          if (change) await refresh(level());
          return change;
        } catch (error) {
          if (!isApiRequestError(error)) throw error;
          intent.settle(error.error);
          wait.start(error.error.retryAfterSeconds);
          patchState(store, { failure: error.error });
          // A half-done first feature still shows the module it made.
          if (outdated(error.error) || store.module()) await refresh(level());
          return null;
        } finally {
          patchState(store, { busy: false });
        }
      };
      const ready = (): string | null =>
        !store.busy() && wait.ready() && viewport.allowsMutation() ? tree.projectId() : null;

      const create = (projectId: string, body: CreateNodeRequest) =>
        data.nodes.create(projectId, body, intent.keyFor(body));

      const createUnder = (projectId: string, parent: NodeDto | null, title: string) => {
        const parentId = parent?.node_id ?? null;
        const kind = parent ? CHILD_KIND[parent.kind] : 'module';
        if (kind === null) return Promise.resolve(null);
        return run(
          () => parentId,
          async () => {
            const made = await create(projectId, {
              kind,
              title,
              ...(parentId === null ? {} : { parent_id: parentId }),
            });
            return { type: 'created', nodeId: made.node_id, parentId, title };
          },
        );
      };

      const createFirst = (projectId: string, moduleTitle: string, title: string) =>
        run(
          () => store.module()?.id ?? null,
          async () => {
            let module = store.module();
            if (module === null) {
              const made = await create(projectId, { kind: 'module', title: moduleTitle });
              module = { id: made.node_id, title: moduleTitle };
              patchState(store, { module });
              intent.settle(null);
            }
            const made = await create(projectId, {
              kind: 'feature',
              title,
              parent_id: module.id,
            });
            return { type: 'created', nodeId: made.node_id, parentId: module.id, title };
          },
        );

      const rename = (projectId: string, node: NodeDto, title: string) =>
        run(
          () => node.parent_id,
          async () => {
            const key = intent.keyFor(['rename', node.node_id, node.version, title]);
            await data.nodes.update(projectId, node.node_id, { title }, node.version, key);
            return { type: 'renamed', nodeId: node.node_id, title };
          },
        );

      const remove = (projectId: string, node: NodeDto) =>
        run(
          () => node.parent_id,
          async () => {
            const key = intent.keyFor(['delete', node.node_id, node.version]);
            await data.nodes.remove(projectId, node.node_id, node.version, key);
            if (tree.selectedNodeId() === node.node_id) tree.selectNode(null);
            return { type: 'deleted', parentId: node.parent_id, title: node.title };
          },
        );

      const move = (nodeId: string, delta: -1 | 1): Promise<TreeChange | null> => {
        const projectId = ready();
        const node = find(nodeId);
        if (projectId === null || node === null) return Promise.resolve(null);
        patchState(store, { ...IDLE, projectId, lastMove: { nodeId, delta } });
        return run(
          () => node.parent_id,
          async () => {
            // The tag covers every sibling, so every page has to be in hand before it is built.
            await tree.loadAllChildren(node.parent_id);
            const level = node.parent_id === null ? tree.roots() : tree.children()[node.parent_id];
            if (level?.status !== 'ready' || level.nextCursor !== null || level.error) {
              patchState(store, { blocked: TREE_WRITE_COPY.levelIncomplete });
              return null;
            }
            const ids = level.items.map((item) => item.node_id);
            const from = ids.indexOf(nodeId);
            const to = from + delta;
            const other = ids[to];
            if (from < 0 || other === undefined) return null;
            ids[to] = nodeId;
            ids[from] = other;
            const tag = await nodeOrderTag(level.items);
            const key = intent.keyFor(['reorder', ids, tag]);
            await data.nodes.reorder(projectId, nodeId, ids, tag, key);
            return {
              type: 'moved',
              nodeId,
              title: node.title,
              position: to + 1,
              count: ids.length,
            };
          },
        );
      };

      return {
        find,
        retryReady: wait.ready,
        move,
        retryMove(): Promise<TreeChange | null> {
          const last = store.lastMove();
          return last ? move(last.nodeId, last.delta) : Promise.resolve(null);
        },
        open(edit: TreeEdit): void {
          if (store.busy()) return;
          wait.clear();
          patchState(store, { ...IDLE, projectId: tree.projectId(), edit });
        },
        close(): void {
          if (!store.busy()) patchState(store, IDLE);
        },
        /** Sends the open edit; `names` are the trimmed values of its fields, in order. */
        submit(names: readonly string[]): Promise<TreeChange | null> {
          const edit = store.edit();
          const projectId = ready();
          if (!edit || projectId === null || projectId !== store.projectId()) {
            return Promise.resolve(null);
          }
          const [first = '', second = ''] = names;
          if (edit.type === 'create') return createUnder(projectId, edit.parent, first);
          if (edit.type === 'first') return createFirst(projectId, first, second);
          const node = find(edit.nodeId);
          if (!node) return Promise.resolve(null);
          return edit.type === 'rename' ? rename(projectId, node, first) : remove(projectId, node);
        },
      };
    },
  ),
  withComputed((store, tree = inject(AuthoringStore)) => {
    const current = () => store.projectId() === tree.projectId();
    return {
      activeEdit: computed(() => (current() ? store.edit() : null)),
      activeFailure: computed(() => (current() ? store.failure() : null)),
      activeBlocked: computed(() => (current() ? store.blocked() : null)),
    };
  }),
);
