import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  output,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { MANUAL_RUN_COPY, MANUAL_RUN_STATUS_LABELS } from './manual-runs.copy';
import { RUN_CASE_LIST_COPY, RUN_PAGE_COPY, RUN_STATUS_TONES } from './manual-run.copy';
import { RAIL_WINDOW, type RailRow } from './manual-run.model';

/**
 * The window of fifty cases around the chosen one. Every row is a button, so the whole list is
 * reached with Tab, and the status is a word beside an icon.
 */
@Component({
  selector: 'app-manual-run-case-list',
  imports: [HlmButton, StatusPillComponent, DataTablePagerComponent, InlineFeedbackComponent],
  template: `
    @if (failed()) {
      <app-inline-feedback
        data-pages-failed
        [tone]="'destructive'"
        [title]="pageCopy.pagesFailed"
        [actionLabel]="retryLabel"
        (action)="retry.emit()"
      />
    }
    <ol class="m-0 grid min-w-0 list-none gap-(--eg-space-1) p-0" [attr.aria-label]="copy.label">
      @for (row of rows(); track row.position) {
        <li class="min-w-0">
          <button
            hlmBtn
            type="button"
            [variant]="'ghost'"
            class="grid h-auto min-h-(--eg-control-touch) w-full min-w-0 grid-cols-[auto_minmax(0,1fr)] items-center gap-x-(--eg-space-3) whitespace-normal py-(--eg-space-2) text-start aria-[current=true]:bg-(--eg-accent-soft) aria-disabled:opacity-50"
            [attr.data-row]="row.position"
            [attr.aria-current]="row.position === activePosition() ? 'true' : null"
            [attr.aria-disabled]="!row.loaded"
            (click)="row.loaded && pick.emit(row.position)"
          >
            <span class="min-w-(--eg-space-8) text-muted-foreground tabular-nums">{{
              row.position
            }}</span>
            <span class="grid min-w-0 justify-items-start gap-(--eg-space-1)">
              @if (row.loaded) {
                <bdi dir="auto" class="min-w-0 max-w-full font-medium wrap-anywhere">{{
                  row.title || copy.untitled
                }}</bdi>
                <span class="flex flex-wrap items-center gap-(--eg-space-2)">
                  <app-status-pill
                    [tone]="tones[row.status ?? 'not_executed']"
                    [label]="labels[row.status ?? 'not_executed']"
                  />
                  @if (row.unconfirmed) {
                    <span class="text-sm text-(--eg-danger-fg)" data-row-unconfirmed>{{
                      copy.unconfirmed
                    }}</span>
                  } @else if (unsent()[row.runCaseId]) {
                    <span class="text-sm text-muted-foreground" data-row-unsent>{{
                      copy.unsent
                    }}</span>
                  }
                </span>
              } @else {
                <span class="text-muted-foreground">{{ copy.loading }}</span>
              }
            </span>
          </button>
        </li>
      }
    </ol>
    @if (total() > windowSize) {
      <app-data-table-pager
        class="block"
        [page]="page()"
        [pageSize]="windowSize"
        [total]="total()"
        [count]="rows().length"
        [hasNext]="page() < pages()"
        [busy]="loading()"
        [loadedCaption]="copy.caption"
        (previous)="pageChange.emit(page() - 1)"
        (next)="pageChange.emit(page() + 1)"
      />
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 content-start gap-(--eg-space-3)' },
})
export class ManualRunCaseListComponent {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  readonly rows = input.required<readonly RailRow[]>();
  readonly activePosition = input<number | null>(null);
  readonly page = input.required<number>();
  readonly total = input.required<number>();
  readonly loading = input(false);
  readonly failed = input(false);
  /** Run case ids holding a note or file that no 2xx has saved. */
  readonly unsent = input<Readonly<Record<string, true>>>({});
  readonly pick = output<number>();
  readonly pageChange = output<number>();
  readonly retry = output<void>();

  protected readonly copy = RUN_CASE_LIST_COPY;
  protected readonly pageCopy = RUN_PAGE_COPY;
  protected readonly retryLabel = MANUAL_RUN_COPY.retry;
  protected readonly labels = MANUAL_RUN_STATUS_LABELS;
  protected readonly tones = RUN_STATUS_TONES;
  protected readonly windowSize = RAIL_WINDOW;
  protected readonly pages = computed(() => Math.ceil(this.total() / RAIL_WINDOW));

  focusRow(position: number): void {
    this.host.nativeElement.querySelector<HTMLElement>(`[data-row="${position}"]`)?.focus();
  }
}
