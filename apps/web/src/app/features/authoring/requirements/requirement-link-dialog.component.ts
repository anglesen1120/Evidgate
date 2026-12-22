import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  inject,
  output,
  signal,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import type { ChecklistItemDto, ManualCaseListItemDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';

import type { ApiError } from '../../../core/http/api-error';
import { AuthoringDataService } from '../authoring-data.service';
import { REQUIREMENT_LINK_DIALOG_COPY } from './requirement-link-dialog.copy';
import { RequirementCoverageStore } from './requirement-coverage.store';
import { RequirementsRoute } from './requirements-route';

export type LinkTargetKind = 'item' | 'case';

interface CandidateRow {
  readonly id: string;
  readonly code: string | null;
  readonly title: string;
}

interface CandidatePage {
  readonly rows: readonly CandidateRow[];
  readonly next: string | null;
}

/**
 * Picks one checklist item or manual case to pin to the viewed requirement head. The selection is
 * never authority: the server re-checks scope, and the pin carries the head the user saw.
 */
@Component({
  selector: 'app-requirement-link-dialog',
  imports: [FormsModule, HlmButton, HlmDialogImports],
  templateUrl: './requirement-link-dialog.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementLinkDialogComponent {
  private readonly coverage = inject(RequirementCoverageStore);
  private readonly authoring = inject(AuthoringDataService);
  private readonly route = inject(RequirementsRoute);
  private readonly destroyRef = inject(DestroyRef);

  readonly done = output<void>();

  protected readonly copy = REQUIREMENT_LINK_DIALOG_COPY;
  protected readonly kind = signal<LinkTargetKind>('item');
  protected readonly term = signal('');
  protected readonly rows = signal<readonly CandidateRow[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly listStatus = signal<'loading' | 'ready' | 'error'>('loading');
  protected readonly selectedId = signal<string | null>(null);
  protected readonly alreadyLinked = signal(false);

  protected readonly headNo = computed(() => this.coverage.view()?.head_version_no ?? null);
  protected readonly busy = computed(() => this.coverage.linkBusy());
  protected readonly failure = computed<ApiError | null>(() => this.coverage.linkFailure());
  protected readonly selected = computed(
    () => this.rows().find((row) => row.id === this.selectedId()) ?? null,
  );
  protected readonly canConfirm = computed(
    () => this.selected() !== null && !this.busy() && this.headNo() !== null,
  );

  private controller: AbortController | null = null;
  private searchTimer = 0;

  constructor() {
    this.destroyRef.onDestroy(() => {
      this.controller?.abort();
      clearTimeout(this.searchTimer);
    });
    this.reload(null);
  }

  protected setKind(kind: LinkTargetKind): void {
    if (this.kind() === kind) return;
    this.kind.set(kind);
    this.selectedId.set(null);
    this.reload(null);
  }

  protected onTermChange(term: string): void {
    this.term.set(term);
    clearTimeout(this.searchTimer);
    this.searchTimer = window.setTimeout(() => this.reload(null), 250);
  }

  protected loadMore(): void {
    const cursor = this.nextCursor();
    if (cursor) this.reload(cursor);
  }

  protected select(id: string): void {
    this.selectedId.set(id);
    this.alreadyLinked.set(false);
  }

  protected failureText(error: ApiError): string {
    if (error.status === 412) return this.copy.failureConflict;
    if (error.status === 409) return this.copy.failureStale;
    return this.copy.failureGeneric;
  }

  protected async confirm(): Promise<void> {
    const chosen = this.selected();
    const headId = this.coverage.view()?.head_version_id;
    if (!chosen || !headId) return;
    const target =
      this.kind() === 'item' ? { checklistItemId: chosen.id } : { manualTestCaseId: chosen.id };
    const linked = await this.coverage.link(target, headId);
    if (!linked) return;
    if (this.coverage.linkChanged() === false) {
      this.alreadyLinked.set(true);
      return;
    }
    this.done.emit();
  }

  private reload(cursor: string | null): void {
    this.controller?.abort();
    const controller = new AbortController();
    this.controller = controller;
    if (cursor === null) this.rows.set([]);
    this.listStatus.set('loading');
    this.load(cursor, this.term().trim(), controller.signal)
      .then((page) => {
        if (controller.signal.aborted) return;
        this.rows.update((current) => (cursor === null ? page.rows : [...current, ...page.rows]));
        this.nextCursor.set(page.next);
        this.listStatus.set('ready');
      })
      .catch(() => {
        if (controller.signal.aborted) return;
        this.listStatus.set('error');
      });
  }

  private async load(
    cursor: string | null,
    term: string,
    signal: AbortSignal,
  ): Promise<CandidatePage> {
    const projectId = this.route.scope()?.projectId ?? '';
    if (this.kind() === 'item') {
      const response = await this.authoring.listChecklistItems(
        projectId,
        { state: 'active', ...(cursor ? { cursor } : {}) },
        signal,
      );
      return {
        rows: response.items
          .filter((item: ChecklistItemDto) => matches(item.title, term))
          .map((item) => ({ id: item.item_id, code: null, title: item.title })),
        next: response.next_cursor,
      };
    }
    const response = await this.authoring.listManualCases(
      projectId,
      { ...(term ? { q: term } : {}), ...(cursor ? { cursor } : {}) },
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
}

function matches(title: string, term: string): boolean {
  return term === '' || title.toLocaleLowerCase().includes(term.toLocaleLowerCase());
}
