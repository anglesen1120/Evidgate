import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardContent, HlmCardHeader } from '@evidgate/ui/card';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { rowsDuringFetch } from '../../../shared/ui/data-table/rows-during-fetch';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { ImportHistoryTableComponent } from './import-history-table.component';
import { IMPEX_COPY } from './import-export.copy';
import { ImportStore } from './import.store';

/** Append-only import versions of the current project, beside the validated scope. */
@Component({
  selector: 'app-import-history-card',
  imports: [
    HlmButton,
    HlmCard,
    HlmCardContent,
    HlmCardHeader,
    DataTablePagerComponent,
    SectionHeaderComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    ImportHistoryTableComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <section hlmCard class="min-w-0" aria-labelledby="import-history-title" data-import-history>
      <app-section-header
        hlmCardHeader
        class="border-b border-border"
        [size]="'subsection'"
        [titleId]="'import-history-title'"
        [title]="copy.history"
        [description]="copy.historyHint"
      />
      <div hlmCardContent class="grid min-w-0 gap-(--eg-space-4)">
        @if (rows().length || store.history.isLoading()) {
          <app-import-history-table [fetching]="store.history.isLoading()" [rows]="rows()" />
        }
        @if (history()?.error; as error) {
          <app-request-state [status]="'error'" [error]="error" />
          @if (error.retryable) {
            <button
              hlmBtn
              [variant]="'outline'"
              type="button"
              [disabled]="store.history.isLoading() || !store.historyRetryReady()"
              (click)="store.retryHistory()"
            >
              {{ copy.retry }}
            </button>
          }
        } @else if (store.history.error()) {
          <app-inline-feedback [title]="copy.historyFailed" [tone]="'warning'" />
        }
        @if (history()?.page; as page) {
          @if (!page.items.length) {
            <app-request-state
              [status]="'ready'"
              [emptyIcon]="'lucideClock'"
              [empty]="true"
              [emptyTitle]="copy.historyEmpty"
            />
          }
        }
        <footer
          class="flex min-w-0 flex-wrap items-center gap-(--eg-space-3) border-t border-border pt-(--eg-space-3)"
        >
          <app-data-table-pager
            [page]="store.historyPage()"
            [pageSize]="store.historyPageSize()"
            [count]="history()?.page?.items?.length ?? 0"
            [hasNext]="!!history()?.page?.next_cursor"
            [busy]="store.history.isLoading() || !store.historyRetryReady()"
            [fetching]="store.history.isLoading()"
            (previous)="store.previousHistory()"
            (next)="store.nextHistory()"
            (pageSizeChange)="store.setHistoryPageSize($event)"
          />
          <button
            hlmBtn
            [variant]="'outline'"
            type="button"
            class="min-h-(--eg-control-touch) w-fit whitespace-normal"
            data-history-refresh
            [disabled]="store.history.isLoading() || !store.historyRetryReady()"
            (click)="store.refreshHistory()"
          >
            {{ copy.historyRefresh }}
          </button>
        </footer>
      </div>
    </section>
  `,
})
export class ImportHistoryCardComponent {
  protected readonly store = inject(ImportStore);
  protected readonly copy = IMPEX_COPY;
  protected readonly history = computed(() => this.store.historyDisplay());
  private readonly scope = computed(
    () => {
      const work = this.store.work();
      return this.store.canReadHistory() && work.file && work.project
        ? { file: work.file, project: work.project, batch: work.committed?.batch_id }
        : null;
    },
    { equal: (a, b) => a?.file === b?.file && a?.project === b?.project && a?.batch === b?.batch },
  );
  protected readonly rows = rowsDuringFetch(
    this.scope,
    this.store.history.isLoading,
    () => this.history()?.page?.items ?? [],
  );
}
