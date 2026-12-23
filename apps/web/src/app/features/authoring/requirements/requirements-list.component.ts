import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  signal,
  viewChild,
  type TemplateRef,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import type { RequirementListItemDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardTitle } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { HlmAlertImports } from '@evidgate/ui/alert';
import { DataTableComponent } from '../../../shared/ui/data-table/data-table.component';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import type {
  DataTableColumn,
  DataTableCellContext,
} from '../../../shared/ui/data-table/data-table-column';
import { RowActionComponent } from '../../../shared/ui/data-table/row-action.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { REQUIREMENT_KINDS, type RequirementKind } from './requirements.model';
import { REQUIREMENT_KIND_LABELS, REQUIREMENTS_COPY } from './requirements.copy';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';
import { REQUIREMENTS_LIST_COPY } from './requirements-list.copy';
import { RequirementViewDialogComponent } from './requirement-view-dialog.component';

type KindFilter = 'all' | RequirementKind;

@Component({
  selector: 'app-requirements-list',
  imports: [
    FormsModule,
    RouterLink,
    HlmButton,
    HlmCard,
    HlmCardTitle,
    HlmInput,
    HlmLabel,
    HlmAlertImports,
    HlmSelectImports,
    DataTableComponent,
    DataTablePagerComponent,
    RowActionComponent,
    CopyableIdentifierComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    AbsoluteTimeComponent,
    RequirementViewDialogComponent,
  ],
  templateUrl: './requirements-list.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementsListComponent {
  protected readonly store = inject(RequirementsStore);
  protected readonly route = inject(RequirementsRoute);
  readonly selectedId = input<string | null>(null);

  protected readonly copy = REQUIREMENTS_LIST_COPY;
  protected readonly sharedCopy = REQUIREMENTS_COPY;
  protected readonly kindLabels = REQUIREMENT_KIND_LABELS;
  protected readonly kinds: readonly KindFilter[] = ['all', ...REQUIREMENT_KINDS];
  protected readonly kindOptionLabel = (kind: KindFilter): string =>
    kind === 'all' ? this.copy.allKinds : this.kindLabels[kind];
  protected readonly rowId = (row: RequirementListItemDto): string => row.requirement_id;

  protected readonly viewedId = signal<string | null>(null);
  protected readonly searchDraft = signal<string | null>(null);

  private readonly viewCell =
    viewChild.required<TemplateRef<DataTableCellContext<RequirementListItemDto>>>('viewCell');
  private readonly titleCell =
    viewChild.required<TemplateRef<DataTableCellContext<RequirementListItemDto>>>('titleCell');
  private readonly updatedCell =
    viewChild.required<TemplateRef<DataTableCellContext<RequirementListItemDto>>>('updatedCell');
  private readonly idCell =
    viewChild.required<TemplateRef<DataTableCellContext<RequirementListItemDto>>>('idCell');
  private readonly parentCell =
    viewChild.required<TemplateRef<DataTableCellContext<RequirementListItemDto>>>('parentCell');
  /** Titles of the loaded rows; a parent outside them is shown by its id. */
  private readonly titles = computed(
    () => new Map(this.store.rows().map((row) => [row.requirement_id, row.title])),
  );

  protected readonly fetching = computed(() => this.store.status() === 'loading');
  protected readonly stateStatus = computed<'loading' | 'ready' | 'error'>(() => {
    const status = this.store.status();
    return status === 'error' ? 'error' : status === 'ready' ? 'ready' : 'loading';
  });
  protected readonly rows = computed(() => this.store.visibleRows());
  protected readonly loaded = computed(() => this.store.rows().length);
  protected readonly noMatch = computed(
    () => this.store.status() === 'ready' && this.loaded() > 0 && this.rows().length === 0,
  );
  protected readonly searchValue = computed(() => this.searchDraft() ?? this.store.search());
  protected readonly filtersActive = computed(() => this.store.filtering());
  // Counts mean nothing until a read succeeds.
  protected readonly shownCaption = computed(() =>
    this.store.status() === 'ready' ? this.copy.shown(this.rows().length, this.loaded()) : '',
  );
  protected readonly loadedCaption = computed(() => this.copy.loadedCaption(this.loaded()));

  protected readonly columns = computed<DataTableColumn<RequirementListItemDto>[]>(() => [
    {
      id: 'title',
      header: this.copy.columns.title,
      role: 'identity',
      priority: 'primary',
      cell: (row) => row.title,
      cellTemplate: this.titleCell(),
    },
    {
      id: 'requirementId',
      header: this.copy.dialog.id,
      role: 'text',
      priority: 'secondary',
      cell: (row) => row.requirement_id,
      cellTemplate: this.idCell(),
    },
    {
      id: 'kind',
      header: this.copy.columns.kind,
      role: 'text',
      priority: 'secondary',
      cell: (row) => this.kindLabels[row.kind] ?? row.kind,
    },
    {
      id: 'version',
      header: this.copy.columns.version,
      role: 'number',
      align: 'end',
      priority: 'secondary',
      cell: (row) => row.head_version_no,
    },
    {
      id: 'externalRef',
      header: this.copy.columns.externalRef,
      role: 'text',
      priority: 'secondary',
      cell: (row) => row.external_ref ?? this.copy.notSet,
    },
    {
      id: 'parent',
      header: this.copy.columns.parent,
      role: 'text',
      priority: 'secondary',
      cell: (row) => this.parentTitle(row) ?? row.parent_requirement_id ?? this.copy.notSet,
      cellTemplate: this.parentCell(),
    },
    {
      id: 'updated',
      header: this.copy.columns.updated,
      role: 'date',
      priority: 'secondary',
      cell: (row) => row.updated_at,
      cellTemplate: this.updatedCell(),
    },
    {
      id: 'actions',
      header: this.copy.columns.actions,
      role: 'actions',
      priority: 'primary',
      cell: () => '',
      cellTemplate: this.viewCell(),
    },
  ]);

  protected parentTitle(row: RequirementListItemDto): string | undefined {
    const parent = row.parent_requirement_id;
    if (parent === null) return undefined;
    const title = this.titles().get(parent);
    return title === undefined ? undefined : title || this.sharedCopy.untitled;
  }

  protected viewName(row: RequirementListItemDto): string {
    return this.copy.viewNamed(row.title);
  }

  protected isSelected(row: RequirementListItemDto): boolean {
    return row.requirement_id === this.selectedId();
  }

  protected onSearch(value: string): void {
    this.searchDraft.set(value);
    this.store.setSearch(value);
  }

  protected onKind(value: KindFilter): void {
    this.store.setKindFilter(value);
  }

  protected clearFilters(): void {
    this.searchDraft.set(null);
    this.store.setSearch('');
    this.store.setKindFilter('all');
  }

  protected view(row: RequirementListItemDto): void {
    this.viewedId.set(row.requirement_id);
  }

  protected closeView(): void {
    this.viewedId.set(null);
  }
}
