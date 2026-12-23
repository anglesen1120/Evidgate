import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  TemplateRef,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import type { TrackerImportPreviewItem } from '@evidgate/sdk';
import type { DataTableCellContext, DataTableColumn } from '../../shared/ui/data-table';
import { DataTableComponent } from '../../shared/ui/data-table/data-table.component';
import { DesktopMutationDirective } from '../../shared/ui/narrow/desktop-mutation.directive';
import { NarrowMutationPolicy } from '../../shared/ui/narrow/narrow-mutation-policy';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import { TrackerImportStore } from './tracker-import.store';

type CellTemplate = TemplateRef<DataTableCellContext<TrackerImportPreviewItem>>;

/** What an import would write. Tracker titles and excerpts are interpolated as text only. */
@Component({
  selector: 'app-tracker-import-preview',
  imports: [DataTableComponent, DesktopMutationDirective, HlmButton, InlineFeedbackComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-3)' },
  template: `
    @let copy = store.copy().preview;
    <h4 #heading tabindex="-1" class="m-0 text-sm font-semibold wrap-anywhere">
      {{ copy.previewTitle }}
    </h4>
    @if (empty()) {
      <app-inline-feedback
        data-preview-empty
        [tone]="'info'"
        [title]="copy.empty"
        [announcement]="'off'"
      />
    } @else {
      <app-data-table
        class="min-w-0"
        [fitToContainer]="true"
        [rowHeight]="'default'"
        [columns]="columns()"
        [rows]="rows()"
        [rowId]="rowId"
        [caption]="copy.caption"
      />
      @if (store.preview()?.next_cursor) {
        <div class="flex min-w-0 flex-wrap items-center gap-(--eg-space-3)">
          <button
            *appDesktopMutation
            hlmBtn
            data-show-more
            type="button"
            [variant]="'outline'"
            class="h-auto min-h-(--eg-control-touch) w-fit whitespace-normal"
            [attr.aria-disabled]="store.blocked()"
            (click)="showMore()"
          >
            {{ store.pending() === 'more' ? copy.loadingMore : copy.showMore }}
          </button>
          <p class="m-0 text-sm text-muted-foreground" data-more-note>{{ copy.moreNote }}</p>
        </div>
      }
      <button
        *appDesktopMutation
        hlmBtn
        data-import
        type="button"
        class="h-auto min-h-(--eg-control-touch) w-fit whitespace-normal"
        [attr.aria-disabled]="store.blocked()"
        (click)="runImport()"
      >
        {{ store.pending() === 'import' ? copy.importing : copy.importButton }}
      </button>
    }

    <!-- Short values never wrap: the table would otherwise squeeze them to a letter per line. -->
    <ng-template #keyCell let-value="value">
      <span class="inline-block font-mono whitespace-nowrap">{{ value }}</span>
    </ng-template>
    <ng-template #shortCell let-value="value">
      <span class="inline-block min-w-[3ch] whitespace-nowrap">{{ value }}</span>
    </ng-template>
    <ng-template #titleCell let-row>
      <span class="grid min-w-0 gap-(--eg-space-1) wrap-anywhere">
        <bdi>{{ row.title }}</bdi>
        @if (row.body_excerpt) {
          <bdi class="text-muted-foreground" data-excerpt>{{ row.body_excerpt }}</bdi>
        }
      </span>
    </ng-template>
  `,
})
export class TrackerImportPreviewComponent {
  private readonly policy = inject(NarrowMutationPolicy);
  protected readonly store = inject(TrackerImportStore);
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');
  private readonly keyCell = viewChild.required<CellTemplate>('keyCell');
  private readonly shortCell = viewChild.required<CellTemplate>('shortCell');
  private readonly titleCell = viewChild.required<CellTemplate>('titleCell');

  protected readonly rows = computed(() => this.store.preview()?.items ?? []);
  protected readonly empty = computed(() => {
    const preview = this.store.preview();
    return preview !== null && preview.items.length === 0 && preview.next_cursor === null;
  });
  protected readonly rowId = (row: TrackerImportPreviewItem): string => row.key;
  protected readonly columns = computed<readonly DataTableColumn<TrackerImportPreviewItem>[]>(
    () => {
      const copy = this.store.copy().preview;
      const short = this.shortCell();
      return [
        {
          id: 'key',
          header: copy.key,
          cell: (row) => row.key,
          cellTemplate: this.keyCell(),
          role: 'identity',
        },
        {
          id: 'kind',
          header: copy.kind,
          cell: (row) => copy.kinds[row.kind],
          cellTemplate: short,
          role: 'status',
        },
        {
          id: 'title',
          header: copy.titleColumn,
          cell: (row) => row.title,
          cellTemplate: this.titleCell(),
          role: 'text',
          priority: 'primary',
        },
        {
          id: 'criteria',
          header: copy.criteria,
          cell: (row) => row.acceptance_criteria_count,
          cellTemplate: short,
          role: 'number',
          align: 'end',
        },
        {
          id: 'becomes',
          header: copy.becomes,
          cell: (row) => (row.becomes === 'requirement' ? copy.requirement : copy.trackerItem),
          cellTemplate: short,
          role: 'status',
        },
      ];
    },
  );

  constructor() {
    afterRenderEffect(() => {
      this.store.preview();
      if (this.store.takeFocus('preview')) this.heading().nativeElement.focus();
    });
  }

  protected showMore(): void {
    if (this.policy.allowsMutation()) void this.store.showMore();
  }

  protected runImport(): void {
    if (this.policy.allowsMutation()) void this.store.runImport();
  }
}
