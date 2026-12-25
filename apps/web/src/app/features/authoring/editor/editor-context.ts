// What the case detail does not carry and other routes serve: the parent item's title, its place in
// the feature tree and how the shown version was written. Each read fails on its own, and the record
// then keeps the identifiers the case itself supplies.
import { computed, inject, Injectable, resource } from '@angular/core';
import { AuthoringEditorDataService } from '../../../core/data/authoring-editor-data.service';
import { AuthoringReadsService } from '../../../core/data/authoring-reads.service';
import { EditorStore } from './editor.store';

const ITEM_PAGE = 200;
/** A node with more items than this shows its identifier only. */
const ITEM_PAGES = 5;

/** Where the case hangs: saving a new version does not move it. */
interface PlaceRef {
  readonly project: string;
  readonly nodeId: string;
  readonly itemId: string;
}
interface VersionRef {
  readonly project: string;
  readonly caseId: string;
  readonly version: number;
}

@Injectable()
export class EditorContext {
  private readonly store = inject(EditorStore);
  private readonly reads = inject(AuthoringReadsService);
  private readonly editor = inject(AuthoringEditorDataService);

  private readonly place = computed<PlaceRef | undefined>(
    () => {
      const scope = this.store.scope();
      const view = this.store.base()?.view;
      return scope && view
        ? { project: scope.project, nodeId: view.node_id, itemId: view.checklist_item_id }
        : undefined;
    },
    {
      equal: (a, b) =>
        a?.project === b?.project && a?.nodeId === b?.nodeId && a?.itemId === b?.itemId,
    },
  );

  private readonly shown = computed<VersionRef | undefined>(
    () => {
      const scope = this.store.scope();
      const view = this.store.base()?.view;
      return scope && view
        ? { project: scope.project, caseId: scope.caseId, version: view.version }
        : undefined;
    },
    {
      equal: (a, b) =>
        a?.project === b?.project && a?.caseId === b?.caseId && a?.version === b?.version,
    },
  );

  private readonly itemRead = resource({
    params: () => this.place(),
    loader: async ({ params, abortSignal }) => {
      let cursor: string | null = null;
      for (let page = 0; page < ITEM_PAGES; page++) {
        const answer = await this.reads.listChecklistItems(
          params.project,
          { node_id: params.nodeId, limit: ITEM_PAGE, ...(cursor ? { cursor } : {}) },
          abortSignal,
        );
        const found = answer.items.find((item) => item.item_id === params.itemId);
        cursor = answer.next_cursor;
        if (found || !cursor) return found ?? null;
      }
      return null;
    },
  });

  private readonly nodeRead = resource({
    params: () => this.place(),
    loader: ({ params, abortSignal }) =>
      this.reads.listTree(params.project, { node_id: params.nodeId, limit: 1 }, abortSignal),
  });

  private readonly versionRead = resource({
    params: () => this.shown(),
    loader: async ({ params, abortSignal }) => {
      const answer = await this.editor.versions(
        params.project,
        params.caseId,
        { limit: 1 },
        abortSignal,
      );
      // Only the row of the version on screen is its provenance.
      return answer.items.find((row) => row.version_no === params.version) ?? null;
    },
  });

  readonly item = computed(() =>
    this.itemRead.hasValue() ? (this.itemRead.value() ?? null) : null,
  );
  readonly nodePath = computed(() => {
    const answer = this.nodeRead.hasValue() ? this.nodeRead.value() : undefined;
    return answer?.node
      ? [...(answer.path ?? []), answer.node].map((node) => node.title).join(' / ')
      : null;
  });
  readonly provenance = computed(() =>
    this.versionRead.hasValue() ? (this.versionRead.value() ?? null) : null,
  );
  readonly provenanceLoading = computed(() => this.versionRead.isLoading());
  readonly treeLink = computed(() => this.link('authoring'));
  readonly pendingLink = computed(() => this.link('pending-changes'));

  private link(segment: string): string[] | null {
    const scope = this.store.scope();
    return scope ? ['/orgs', scope.org, 'projects', scope.project, segment] : null;
  }
}
