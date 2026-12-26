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
import { StatusPillComponent, type StatusTone } from '../chips/status-pill.component';
import { CopyValueButtonComponent } from '../values/copy-value-button.component';
import { DataTableComponent } from '../data-table/data-table.component';
import type { DataTableCellContext, DataTableColumn } from '../data-table/data-table-column';
import { DataTablePagerComponent } from '../data-table/data-table-pager.component';
import { ReportAnnouncer } from './report-announcer';
import type { ReportStatusColumn } from './report-blocks';
import { REPORT_DOCUMENT_COPY } from './report-document.copy';

interface Row {
  readonly key: number;
  readonly cells: readonly string[];
  readonly tone: StatusTone;
  readonly copyId: string | undefined;
}

const PAGE_SIZE = 20;

/** One report table; more than twenty rows are paged here, so nothing is ever virtualized. */
@Component({
  selector: 'app-report-document-table',
  imports: [
    CopyValueButtonComponent,
    DataTableComponent,
    DataTablePagerComponent,
    StatusPillComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-2)' },
  template: `
    <ng-template #cell let-value="value">
      <bdi class="whitespace-pre-wrap wrap-anywhere">{{ value }}</bdi>
    </ng-template>
    <ng-template #idCell let-row let-value="value">
      <span class="flex min-w-0 items-start gap-(--eg-space-2)">
        <bdi class="min-w-0 whitespace-pre-wrap wrap-anywhere">{{ value }}</bdi>
        <app-copy-value-button
          [value]="row.copyId ?? ''"
          [label]="value"
          [copyLabel]="copyIdLabel(value)"
          [iconOnly]="true"
        />
      </span>
    </ng-template>
    <ng-template #statusCell let-row let-value="value">
      <app-status-pill [tone]="row.tone" [label]="value" />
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
  private readonly announcer = inject(ReportAnnouncer);
  protected readonly locale = inject(LOCALE_ID);
  protected readonly smallest = PAGE_SIZE;

  readonly caption = input.required<string>();
  readonly columns = input.required<readonly string[]>();
  readonly rows = input.required<readonly (readonly string[])[]>();
  readonly status = input<ReportStatusColumn>();
  readonly copyIds = input<readonly string[]>();

  private readonly cell = viewChild.required<TemplateRef<DataTableCellContext<Row>>>('cell');
  private readonly idCell = viewChild.required<TemplateRef<DataTableCellContext<Row>>>('idCell');
  private readonly statusCell =
    viewChild.required<TemplateRef<DataTableCellContext<Row>>>('statusCell');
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
    const tones = this.status()?.tones;
    return this.rows()
      .slice(start, start + this.pageSize())
      .map((cells, index) => ({
        key: start + index,
        cells,
        tone: tones?.[start + index] ?? 'neutral',
        copyId: this.copyIds()?.[start + index],
      }));
  });
  protected readonly tableColumns = computed<DataTableColumn<Row>[]>(() => {
    const cellTemplate = this.cell();
    const statusTemplate = this.statusCell();
    const statusColumn = this.status()?.column;
    const firstTemplate = this.copyIds() === undefined ? cellTemplate : this.idCell();
    return this.columns().map((header, index) => ({
      id: `c${index}`,
      header,
      cell: (row: Row) => row.cells[index] ?? '',
      // Every column is content: a secondary one is squeezed until words break.
      priority: 'primary',
      ...(index === statusColumn
        ? { role: 'status', cellTemplate: statusTemplate }
        : { overflow: 'wrap', cellTemplate: index === 0 ? firstTemplate : cellTemplate }),
    }));
  });
  protected readonly rowId = (row: Row): number => row.key;

  protected copyIdLabel(name: string): string {
    return $localize`:@@shared.report-document.copy-id:Copy the ID of ${name}:NAME:`;
  }

  protected show(page: number): void {
    this.page.set(page);
    this.announcer.message.set(REPORT_DOCUMENT_COPY.page(page, this.caption()));
  }

  protected resize(size: number): void {
    this.pageSize.set(size);
    this.show(1);
  }
}
