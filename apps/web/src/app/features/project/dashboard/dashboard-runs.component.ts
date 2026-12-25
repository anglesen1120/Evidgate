import {
  ChangeDetectionStrategy,
  Component,
  computed,
  input,
  linkedSignal,
  TemplateRef,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import type { RunSummary } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { RowActionComponent } from '../../../shared/ui/data-table/row-action.component';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import {
  DataTableComponent,
  type DataTableCellContext,
  type DataTableColumn,
} from '../../../shared/ui/data-table';
import { DecisionChipComponent } from '../../../shared/ui/verdict/decision-chip.component';
import { EvidenceBadgeComponent } from '../../../shared/ui/verdict/evidence-badge.component';
import { RunStatePillComponent } from '../../../shared/ui/chips/run-state-pill.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';

@Component({
  selector: 'app-dashboard-runs',
  imports: [
    DataTableComponent,
    AbsoluteTimeComponent,
    RowActionComponent,
    HlmDialogImports,
    HlmButton,
    RouterLink,
    DecisionChipComponent,
    EvidenceBadgeComponent,
    RunStatePillComponent,
    CopyableIdentifierComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <app-data-table
      class="[&>.caption]:sr-only"
      [busy]="fetching()"
      [rows]="rows()"
      [columns]="columns()"
      [rowId]="rowId"
      [caption]="copy.caption"
      [fitToContainer]="true"
    />
    <ng-template #identity let-row>
      @if (row.ref.name; as name) {
        <bdi>{{ displayRef(name) }}</bdi>
      } @else {
        <app-absolute-time [value]="row.created_at" />
      }
    </ng-template>
    <ng-template #created let-row>
      <app-absolute-time [value]="row.created_at" [utcColumn]="true" />
    </ng-template>
    <ng-template #decision let-row
      ><app-decision-chip
        [decision]="row.decision ?? 'pending'"
        [compact]="true"
        [showDetail]="false"
    /></ng-template>
    <ng-template #state let-row
      ><app-run-state-pill [state]="row.state" [compact]="true"
    /></ng-template>
    <ng-template #completeness let-row
      ><app-evidence-badge [completeness]="row.completeness" [compact]="true"
    /></ng-template>
    <ng-template #view let-row>
      <button
        appRowAction
        #trigger
        data-dashboard-run-view
        [label]="viewLabel(row)"
        [attr.aria-haspopup]="'dialog'"
        [attr.aria-label]="viewLabel(row)"
        (click)="inspected.set({ row, trigger: trigger.nativeElement })"
      ></button>
    </ng-template>
    @if (inspected(); as selection) {
      <hlm-dialog
        [state]="'open'"
        [restoreFocus]="selection.trigger"
        [autoFocus]="'first-heading'"
        (closed)="inspected.set(null)"
      >
        <hlm-dialog-content *hlmDialogPortal [size]="'md'" data-dashboard-run-dialog>
          <header hlmDialogHeader>
            <h2 hlmDialogTitle>{{ copy.details }}</h2>
            <p hlmDialogDescription>{{ copy.snapshot }}</p>
          </header>
          <dl class="hlm-field-grid">
            <div class="hlm-field-wide">
              <dt>{{ copy.run }}</dt>
              <dd class="m-0">
                <app-copyable-identifier
                  [value]="selection.row.run_id"
                  [label]="copy.run"
                  [iconOnlyCopy]="true"
                  [truncate]="false"
                />
              </dd>
            </div>
            <div>
              <dt>{{ copy.created }}</dt>
              <dd class="m-0"><app-absolute-time [value]="selection.row.created_at" /></dd>
            </div>
            <div>
              <dt>{{ copy.state }}</dt>
              <dd class="m-0"><app-run-state-pill [state]="selection.row.state" /></dd>
            </div>
            <div data-dashboard-run-completeness>
              <dt>{{ copy.completeness }}</dt>
              <dd class="m-0">
                <app-evidence-badge [completeness]="selection.row.completeness" />
              </dd>
            </div>
            @if (decisionsVisible()) {
              <div>
                <dt>{{ copy.decision }}</dt>
                <dd class="m-0">
                  <app-decision-chip [decision]="selection.row.decision ?? 'pending'" />
                </dd>
              </div>
            }
            <div>
              <dt>{{ copy.ref }}</dt>
              <dd class="m-0">
                <bdi>{{ displayRef(selection.row.ref.name ?? copy.unavailable) }}</bdi>
              </dd>
            </div>
          </dl>
          @if (runLink(); as link) {
            <footer hlmDialogFooter>
              <a
                hlmBtn
                [variant]="'outline'"
                [routerLink]="link.concat(selection.row.run_id)"
                data-dashboard-run-inspect
                >{{ copy.inspect }}</a
              >
            </footer>
          }
        </hlm-dialog-content>
      </hlm-dialog>
    }
  `,
})
export class DashboardRunsComponent {
  readonly fetching = input(false);
  readonly rows = input.required<readonly RunSummary[]>();
  readonly decisionsVisible = input(false);
  /** The route prefix of a run; `null` hides the link, as it does while run screens are closed. */
  readonly runLink = input<readonly string[] | null>(null);
  protected readonly displayRef = escapeFormatChars;
  protected readonly rowId = (row: RunSummary) => row.run_id;
  protected readonly inspected = linkedSignal<
    readonly RunSummary[],
    { row: RunSummary; trigger: HTMLElement } | null
  >({ source: this.rows, computation: () => null });
  private readonly identity =
    viewChild.required<TemplateRef<DataTableCellContext<RunSummary>>>('identity');
  private readonly created =
    viewChild.required<TemplateRef<DataTableCellContext<RunSummary>>>('created');
  private readonly decision =
    viewChild.required<TemplateRef<DataTableCellContext<RunSummary>>>('decision');
  private readonly state =
    viewChild.required<TemplateRef<DataTableCellContext<RunSummary>>>('state');
  private readonly view = viewChild.required<TemplateRef<DataTableCellContext<RunSummary>>>('view');
  private readonly completeness =
    viewChild.required<TemplateRef<DataTableCellContext<RunSummary>>>('completeness');
  protected readonly copy = {
    caption: $localize`:@@project.dashboard.runs-caption:Runs in this sample`,
    run: $localize`:@@project.dashboard.run:Run`,
    decision: $localize`:@@project.dashboard.decision:Decision`,
    state: $localize`:@@project.dashboard.state:State`,
    view: $localize`:@@project.dashboard.view:View`,
    created: $localize`:@@project.dashboard.created:Created (UTC)`,
    details: $localize`:@@project.dashboard.run-details:Run details`,
    snapshot: $localize`:@@project.dashboard.run-snapshot:Read-only facts from the loaded run sample.`,
    ref: $localize`:@@project.dashboard.ref:Reference`,
    completeness: $localize`:@@project.dashboard.completeness:Completeness`,
    inspect: $localize`:@@project.dashboard.inspect-run:Inspect run evidence`,
    unavailable: $localize`:@@project.dashboard.unavailable:Unavailable`,
  };
  protected readonly columns = computed<readonly DataTableColumn<RunSummary>[]>(() => [
    {
      id: 'run',
      header: this.copy.run,
      cell: (row) => (row.ref.name ? this.displayRef(row.ref.name) : row.created_at),
      role: 'identity',
      cellTemplate: this.identity(),
    },
    ...(this.decisionsVisible()
      ? [
          {
            id: 'decision',
            header: this.copy.decision,
            cell: (row: RunSummary) => row.decision ?? '',
            role: 'status' as const,
            cellTemplate: this.decision(),
          },
        ]
      : []),
    {
      id: 'state',
      header: this.copy.state,
      cell: (row) => row.state,
      role: 'status',
      cellTemplate: this.state(),
    },
    {
      id: 'completeness',
      header: this.copy.completeness,
      cell: (row) => row.completeness ?? '',
      role: 'status',
      cellTemplate: this.completeness(),
    },
    {
      id: 'created',
      header: this.copy.created,
      cell: (row) => row.created_at,
      role: 'date',
      priority: 'primary',
      width: { min: 'calc(24ch + var(--eg-space-4) * 2)' },
      cellTemplate: this.created(),
    },
    {
      id: 'view',
      header: this.copy.view,
      cell: () => this.copy.view,
      role: 'actions',
      width: { min: 'max-content', preferred: '1%' },
      cellTemplate: this.view(),
    },
  ]);
  protected viewLabel(row: RunSummary): string {
    const subject = row.ref.name ? this.displayRef(row.ref.name) : row.created_at;
    return $localize`:@@project.dashboard.view-run-subject:View run ${subject}:subject:`;
  }
}
