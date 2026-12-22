import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  linkedSignal,
  viewChild,
  type TemplateRef,
} from '@angular/core';
import type { RequirementVersionDto } from '@evidgate/sdk';
import { HlmAlertImports } from '@evidgate/ui/alert';
import { HlmCard, HlmCardTitle } from '@evidgate/ui/card';
import { DataTableComponent } from '../../../shared/ui/data-table/data-table.component';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import type {
  DataTableCellContext,
  DataTableColumn,
} from '../../../shared/ui/data-table/data-table-column';
import { RowActionComponent } from '../../../shared/ui/data-table/row-action.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { RequirementHistoryStore } from './requirement-history.store';
import { REQUIREMENT_HISTORY_COPY, requirementSourceLabel } from './requirement-history.copy';
import { RequirementVersionDialogComponent } from './requirement-version-dialog.component';
import { RequirementRestoreDialogComponent } from './requirement-restore-dialog.component';

type HistoryDialog = {
  readonly mode: 'view' | 'restore';
  readonly version: RequirementVersionDto;
};

type CellRef = TemplateRef<DataTableCellContext<RequirementVersionDto>>;

@Component({
  selector: 'app-requirement-history',
  imports: [
    HlmAlertImports,
    HlmCard,
    HlmCardTitle,
    DataTableComponent,
    DataTablePagerComponent,
    RowActionComponent,
    CopyableIdentifierComponent,
    RequestStateComponent,
    AbsoluteTimeComponent,
    RequirementVersionDialogComponent,
    RequirementRestoreDialogComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './requirement-history.component.html',
})
export class RequirementHistoryComponent {
  protected readonly history = inject(RequirementHistoryStore);
  readonly requirementId = input<string | null>(null);
  protected readonly copy = REQUIREMENT_HISTORY_COPY;
  protected readonly rowId = (row: RequirementVersionDto): string => row.version_id;
  /** A dialog holds a version of one requirement, so it closes when the requirement changes. */
  protected readonly dialog = linkedSignal<string | null, HistoryDialog | null>({
    source: this.requirementId,
    computation: () => null,
  });

  private readonly authorCell = viewChild.required<CellRef>('authorCell');
  private readonly hashCell = viewChild.required<CellRef>('hashCell');
  private readonly createdCell = viewChild.required<CellRef>('createdCell');
  private readonly viewCell = viewChild.required<CellRef>('viewCell');

  protected readonly fetching = computed(() => this.history.status() === 'loading');
  protected readonly stateStatus = computed<'loading' | 'ready' | 'error'>(() => {
    const status = this.history.status();
    return status === 'error' ? 'error' : status === 'ready' ? 'ready' : 'loading';
  });
  protected readonly loadedCaption = computed(() =>
    this.copy.loaded(String(this.history.versions().length)),
  );
  protected readonly columns = computed<DataTableColumn<RequirementVersionDto>[]>(() => [
    {
      id: 'version',
      header: this.copy.version,
      role: 'number',
      align: 'end',
      priority: 'primary',
      cell: (row) => row.version_no,
    },
    {
      id: 'source',
      header: this.copy.source,
      role: 'text',
      // Short labels only: the role's 12ch floor pushes the table past a 1440px detail pane.
      width: { min: '9ch' },
      priority: 'secondary',
      cell: (row) => requirementSourceLabel(row.source),
    },
    {
      id: 'author',
      header: this.copy.author,
      role: 'identity',
      priority: 'secondary',
      cell: (row) => row.author_membership_id ?? '',
      cellTemplate: this.authorCell(),
    },
    {
      id: 'reason',
      header: this.copy.reason,
      role: 'text',
      priority: 'secondary',
      cell: (row) => row.reason ?? this.copy.noReason,
    },
    {
      id: 'hash',
      header: this.copy.hash,
      role: 'identity',
      priority: 'secondary',
      cell: (row) => row.content_hash,
      cellTemplate: this.hashCell(),
    },
    {
      id: 'created',
      header: this.copy.created,
      role: 'date',
      priority: 'secondary',
      cell: (row) => row.created_at,
      cellTemplate: this.createdCell(),
    },
    {
      id: 'actions',
      header: this.copy.actions,
      role: 'actions',
      priority: 'primary',
      cell: () => '',
      cellTemplate: this.viewCell(),
    },
  ]);

  protected viewName(row: RequirementVersionDto): string {
    return this.copy.viewNamed(row.version_no);
  }

  protected authorText(row: RequirementVersionDto): string {
    return row.author_membership_id ?? this.copy.noAuthor;
  }

  protected view(row: RequirementVersionDto): void {
    this.dialog.set({ mode: 'view', version: row });
  }

  protected startRestore(version: RequirementVersionDto): void {
    this.dialog.set({ mode: 'restore', version });
  }

  protected close(): void {
    this.dialog.set(null);
  }
}
