import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  linkedSignal,
  LOCALE_ID,
  TemplateRef,
  viewChild,
} from '@angular/core';
import { DataTableComponent } from '../../../shared/ui/data-table/data-table.component';
import type {
  DataTableCellContext,
  DataTableColumn,
} from '../../../shared/ui/data-table/data-table-column';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { ReportViewAnnouncer } from './report-view-announcer';
import { REPORT_VIEW_COPY } from './report-view.copy';

interface Row {
  readonly key: number;
  readonly cells: readonly string[];
}

const PAGE_SIZE = 20;

/** One report table; more than twenty rows are paged here, so nothing is ever virtualized. */
@Component({
  selector: 'app-report-document-table',
  imports: [DataTableComponent, DataTablePagerComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-2)' },
  template: `
    <ng-template #cell let-value="value">
      <bdi class="whitespace-pre-wrap wrap-anywhere">{{ value }}</bdi>
    </ng-template>
    <app-data-table
      [columns]="tableColumns()"
      [rows]="pageRows()"
      [rowId]="rowId"
      [caption]="caption()"
      [fitToContainer]="true"
    />
    @if (rows().length > smallest) {
      <app-data-table-pager
        [attr.lang]="locale"
        [page]="page()"
        [pageSize]="pageSize()"
        [total]="rows().length"
        [count]="pageRows().length"
        [hasNext]="page() * pageSize() < rows().length"
        (previous)="show(page() - 1)"
        (next)="show(page() + 1)"
        (pageSizeChange)="resize($event)"
      />
    }
  `,
})
export class ReportDocumentTableComponent {
  private readonly announcer = inject(ReportViewAnnouncer);
  protected readonly locale = inject(LOCALE_ID);
  protected readonly smallest = PAGE_SIZE;

  readonly caption = input.required<string>();
  readonly columns = input.required<readonly string[]>();
  readonly rows = input.required<readonly (readonly string[])[]>();

  private readonly cell = viewChild.required<TemplateRef<DataTableCellContext<Row>>>('cell');
  protected readonly pageSize = linkedSignal<unknown, number>({
    source: this.rows,
    computation: () => PAGE_SIZE,
  });
  protected readonly page = linkedSignal<unknown, number>({
    source: this.rows,
    computation: () => 1,
  });
  protected readonly pageRows = computed<Row[]>(() => {
    const start = (this.page() - 1) * this.pageSize();
    return this.rows()
      .slice(start, start + this.pageSize())
      .map((cells, index) => ({ key: start + index, cells }));
  });
  protected readonly tableColumns = computed<DataTableColumn<Row>[]>(() => {
    const cellTemplate = this.cell();
    return this.columns().map((header, index) => ({
      id: `c${index}`,
      header,
      cell: (row: Row) => row.cells[index] ?? '',
      // Every column is content: a secondary one is squeezed until words break.
      priority: 'primary',
      overflow: 'wrap',
      cellTemplate,
    }));
  });
  protected readonly rowId = (row: Row): number => row.key;

  protected show(page: number): void {
    this.page.set(page);
    this.announcer.message.set(REPORT_VIEW_COPY.page(page, this.caption()));
  }

  protected resize(size: number): void {
    this.pageSize.set(size);
    this.show(1);
  }
}
