import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  output,
  TemplateRef,
  viewChild,
} from '@angular/core';
import type { CaseImportMappingDto } from '@evidgate/sdk';

import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { DataTableValueComponent } from '../../../shared/ui/data-table/data-table-value.component';
import type {
  DataTableCellContext,
  DataTableColumn,
} from '../../../shared/ui/data-table/data-table-column';
import { DataTableComponent } from '../../../shared/ui/data-table/data-table.component';
import { RowActionComponent } from '../../../shared/ui/data-table/row-action.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { isDecidable } from '../../../core/data/case-import-mappings-data.service';
import { MAPPING_COPY, reviewName, stateLabel, viewName } from './case-mapping.copy';

type MappingCell = TemplateRef<DataTableCellContext<CaseImportMappingDto>>;

export interface OpenMapping {
  readonly row: CaseImportMappingDto;
  /** Focus returns here when the dialog closes. */
  readonly opener: HTMLElement;
}

@Component({
  selector: 'app-case-mapping-table',
  imports: [
    DataTableComponent,
    DataTableValueComponent,
    CopyableIdentifierComponent,
    StatusPillComponent,
    RowActionComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <app-data-table
      [busy]="fetching()"
      [progressAtPager]="true"
      [rowHeight]="'default'"
      [columns]="columns()"
      [rows]="rows()"
      [rowId]="rowId"
      [caption]="copy.queue"
    />
    <ng-template #identity let-row let-stacked="stacked">
      <div
        class="grid min-w-0 justify-items-start gap-(--eg-space-1)"
        data-testid="mapping-identity"
        [attr.data-mapping-id]="row.id"
        [attr.data-mapping-highlight]="row.id === highlightId() ? '' : null"
      >
        <bdi class="max-w-full min-w-0 justify-self-stretch font-semibold"
          ><app-data-table-value [value]="display(row.name)" [truncate]="!stacked"
        /></bdi>
        <bdi class="max-w-full min-w-0 justify-self-stretch text-xs text-muted-foreground"
          ><app-data-table-value
            [value]="row.suite_key ? display(row.suite_key) : copy.noSuite"
            [truncate]="!stacked"
        /></bdi>
        <span
          class="max-w-full min-w-0 justify-self-stretch font-mono text-xs text-muted-foreground"
          data-testid="mapping-row-id"
          ><app-data-table-value [value]="row.id" [truncate]="!stacked"
        /></span>
        @if (row.id === highlightId()) {
          <app-status-pill [tone]="'info'" [label]="copy.linked" />
        }
      </div>
    </ng-template>
    <ng-template #producer let-row let-stacked="stacked"
      ><bdi><app-data-table-value [value]="display(row.producer_id)" [truncate]="!stacked" /></bdi
    ></ng-template>
    <ng-template #state let-row
      ><app-status-pill
        [label]="stateOf(row)"
        [tone]="row.state === 'conflicted' ? 'warning' : 'neutral'"
    /></ng-template>
    <ng-template #decision let-row let-stacked="stacked">
      @if (row.case_id ?? (row.state === 'mapped' ? null : row.proposed_case_id); as caseId) {
        <app-copyable-identifier
          [value]="caseId"
          [label]="row.case_id ? copy.boundCase : copy.suggested"
          [truncate]="!stacked"
          [compact]="!stacked"
        />
      } @else {
        <span class="text-muted-foreground">{{
          row.dismissed ? copy.dismissed : copy.noSuggestion
        }}</span>
      }
    </ng-template>
    <ng-template #actions let-row>
      <div class="ms-auto flex w-max items-center justify-end">
        <button
          #action
          appRowAction
          [icon]="decidable(row) ? 'lucidePencil' : 'lucideEye'"
          [label]="actionName(row)"
          [attr.aria-label]="actionName(row)"
          [attr.aria-haspopup]="'dialog'"
          data-testid="mapping-open"
          (click)="opened.emit({ row, opener: action.nativeElement })"
        ></button>
      </div>
    </ng-template>
  `,
})
export class CaseMappingTableComponent {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly rows = input.required<readonly CaseImportMappingDto[]>();
  readonly fetching = input(false);
  readonly highlightId = input<string | null>(null);
  readonly opened = output<OpenMapping>();
  private readonly identity = viewChild.required<MappingCell>('identity');
  private readonly producer = viewChild.required<MappingCell>('producer');
  private readonly state = viewChild.required<MappingCell>('state');
  private readonly decision = viewChild.required<MappingCell>('decision');
  private readonly actions = viewChild.required<MappingCell>('actions');
  protected readonly copy = MAPPING_COPY;
  protected readonly display = escapeFormatChars;
  protected readonly stateOf = stateLabel;
  protected readonly rowId = (row: CaseImportMappingDto) => row.id;
  protected readonly decidable = isDecidable;
  protected readonly actionName = (row: CaseImportMappingDto) =>
    this.decidable(row) ? reviewName(this.display(row.name)) : viewName(this.display(row.name));
  protected readonly columns = computed<readonly DataTableColumn<CaseImportMappingDto>[]>(() => [
    {
      id: 'identity',
      header: this.copy.identity,
      cell: (row) => row.name,
      role: 'identity',
      kind: 'name',
      priority: 'primary',
      overflow: 'truncate',
      cellTemplate: this.identity(),
    },
    {
      id: 'producer',
      header: this.copy.producer,
      cell: (row) => row.producer_id,
      role: 'text',
      priority: 'secondary',
      overflow: 'truncate',
      cellTemplate: this.producer(),
    },
    {
      id: 'state',
      header: this.copy.state,
      cell: stateLabel,
      role: 'status',
      priority: 'primary',
      width: { min: 'calc(14ch + var(--eg-space-4) * 2)', preferred: '1%' },
      cellTemplate: this.state(),
    },
    {
      id: 'decision',
      header: this.copy.decision,
      cell: (row) => row.case_id ?? row.proposed_case_id ?? '',
      role: 'text',
      priority: 'secondary',
      overflow: 'truncate',
      // Room for the shortened ID next to its two icon actions.
      width: { min: 'calc(24ch + var(--eg-space-4) * 2)', preferred: '22%' },
      cellTemplate: this.decision(),
    },
    {
      id: 'actions',
      header: this.copy.actions,
      cell: (row) => this.actionName(row),
      role: 'actions',
      // Records list primary facts first; this keeps the action at the end of each card.
      priority: 'secondary',
      cellTemplate: this.actions(),
    },
  ]);

  constructor() {
    // A deep link brings its row into view once the page holding it is rendered.
    afterRenderEffect(() => {
      if (!this.highlightId() || this.rows().length === 0) return;
      this.host.nativeElement
        .querySelector('[data-mapping-highlight]')
        ?.scrollIntoView({ block: 'nearest' });
    });
  }
}
