import {
  ChangeDetectionStrategy,
  Component,
  computed,
  input,
  TemplateRef,
  viewChild,
} from '@angular/core';

import { DataTableComponent } from '../data-table/data-table.component';
import type { DataTableCellContext, DataTableColumn } from '../data-table/data-table-column';
import { NumberValueComponent } from '../values/number-value.component';
import { creditDecimal } from './credit-amount';

/** One row: what was used, how many calls, and the credits or why they are unknown. */
export interface CreditUsageRow {
  readonly id: string;
  readonly label: string;
  readonly calls: number;
  readonly creditsMicro: number | null;
  readonly unavailableText: string;
}

type Cell = TemplateRef<DataTableCellContext<CreditUsageRow>>;

/** Render-only usage table; caption, headers and row texts come from the caller. */
@Component({
  selector: 'app-credit-usage-table',
  imports: [DataTableComponent, NumberValueComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <app-data-table
      [columns]="columns()"
      [rows]="rows()"
      [rowId]="rowId"
      [rowHeight]="'default'"
      [fitToContainer]="true"
      [caption]="caption()"
    />

    <ng-template #creditsCell let-row>
      @if (row.creditsMicro !== null) {
        <app-number-value [value]="decimal(row.creditsMicro)" />
      } @else {
        <span class="text-muted-foreground" data-credit-unavailable>{{ row.unavailableText }}</span>
      }
    </ng-template>
    <ng-template #callsCell let-row>
      <app-number-value [value]="row.calls" />
    </ng-template>
  `,
})
export class CreditUsageTableComponent {
  readonly rows = input.required<readonly CreditUsageRow[]>();
  readonly caption = input.required<string>();
  readonly subjectHeader = input.required<string>();
  readonly creditsHeader = input.required<string>();
  readonly callsHeader = input.required<string>();

  protected readonly decimal = creditDecimal;
  protected readonly rowId = (row: CreditUsageRow): string => row.id;
  private readonly creditsCell = viewChild.required<Cell>('creditsCell');
  private readonly callsCell = viewChild.required<Cell>('callsCell');

  protected readonly columns = computed<readonly DataTableColumn<CreditUsageRow>[]>(() => [
    {
      id: 'subject',
      header: this.subjectHeader(),
      role: 'identity',
      cell: (row) => row.label,
    },
    {
      id: 'credits',
      header: this.creditsHeader(),
      role: 'text',
      align: 'end',
      // Room for the unavailable reason, which the default text track wraps word by word.
      width: { min: 'calc(24ch + var(--eg-space-4) * 2)' },
      cell: (row) => row.creditsMicro ?? row.unavailableText,
      cellTemplate: this.creditsCell(),
    },
    {
      id: 'calls',
      header: this.callsHeader(),
      role: 'number',
      cell: (row) => row.calls,
      cellTemplate: this.callsCell(),
    },
  ]);
}
