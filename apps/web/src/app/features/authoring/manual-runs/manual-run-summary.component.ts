import {
  ChangeDetectionStrategy,
  Component,
  computed,
  input,
  output,
  type TemplateRef,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import type { ManualOutcomeCountsDto, ManualRunOutcomeSummaryDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard } from '@evidgate/ui/card';
import type { ApiError } from '../../../core/http/api-error';
import type {
  DataTableCellContext,
  DataTableColumn,
} from '../../../shared/ui/data-table/data-table-column';
import { DataTableComponent } from '../../../shared/ui/data-table/data-table.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { ManualRunCountsComponent } from './manual-run-counts.component';
import {
  MANUAL_RUN_COPY,
  MANUAL_RUN_LIST_COPY,
  MANUAL_RUN_STATUS_LABELS,
} from './manual-runs.copy';
import { coverageName, RUN_SUMMARY_COPY } from './manual-run.copy';
import type { Load } from './manual-run.model';

interface SummaryRow {
  readonly id: string;
  readonly title: string;
  readonly reference: string | null;
  readonly counts: ManualOutcomeCountsDto;
}

type Cell = TemplateRef<DataTableCellContext<SummaryRow>>;

const COUNT_KEYS = ['total', 'passed', 'failed', 'blocked', 'skipped', 'not_executed'] as const;

/** Totals of the run, per feature node and per requirement, all from one read. */
@Component({
  selector: 'app-manual-run-summary',
  imports: [
    RouterLink,
    HlmButton,
    HlmCard,
    DataTableComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    ManualRunCountsComponent,
  ],
  template: `
    @if (summary(); as current) {
      @if (current.state === 'open') {
        <app-inline-feedback
          data-provisional
          [tone]="'info'"
          [title]="copy.provisional"
          [announcement]="'off'"
        />
      }
      @if (stale()) {
        <app-inline-feedback
          data-summary-stale
          [tone]="'destructive'"
          [title]="copy.stale"
          [description]="error()?.message"
        />
      }
      <div>
        <button
          hlmBtn
          type="button"
          data-summary-refresh
          [variant]="'outline'"
          class="min-h-(--eg-control-touch) aria-disabled:opacity-50"
          [attr.aria-disabled]="status() === 'loading'"
          (click)="status() !== 'loading' && refresh.emit()"
        >
          {{ refreshLabel }}
        </button>
      </div>
      <section class="grid min-w-0 gap-(--eg-space-2)">
        <h2 class="m-0 text-base font-semibold">{{ copy.totals }}</h2>
        <app-manual-run-counts [counts]="current.counts" [layout]="'grid'" [showTotal]="true" />
      </section>
      <section class="grid min-w-0 gap-(--eg-space-2)" data-summary-nodes>
        <h2 class="m-0 text-base font-semibold">{{ copy.byNode }}</h2>
        @if (nodeRows().length) {
          <div hlmCard class="min-w-0 gap-0 p-0">
            <app-data-table
              [columns]="nodeColumns()"
              [rows]="nodeRows()"
              [rowId]="rowId"
              [rowHeight]="'default'"
              [fitToContainer]="true"
              [caption]="copy.byNode"
            />
          </div>
        } @else {
          <p class="m-0 text-muted-foreground">{{ copy.noNode }}</p>
        }
      </section>
      <section class="grid min-w-0 gap-(--eg-space-2)" data-summary-requirements>
        <h2 class="m-0 text-base font-semibold">{{ copy.byRequirement }}</h2>
        @if (requirementRows().length) {
          <div hlmCard class="min-w-0 gap-0 p-0">
            <app-data-table
              [columns]="requirementColumns()"
              [rows]="requirementRows()"
              [rowId]="rowId"
              [rowHeight]="'default'"
              [fitToContainer]="true"
              [caption]="copy.byRequirement"
            />
          </div>
          <p class="m-0 text-sm text-muted-foreground">{{ copy.double }}</p>
        } @else {
          <p class="m-0 text-muted-foreground" data-no-requirement>{{ copy.noRequirement }}</p>
        }
      </section>
    } @else {
      <app-request-state
        [attr.data-summary-failed]="status() === 'error' ? '' : null"
        [status]="status() === 'error' ? 'error' : 'loading'"
        [loadingLabel]="copy.loading"
        [announceProgress]="false"
        [error]="error()"
        [retryEligible]="true"
        (retry)="refresh.emit()"
      />
    }

    <ng-template #nodeCell let-row>
      @if (base(); as commands) {
        <a
          data-node-link
          class="font-medium text-primary underline-offset-4 hover:underline focus-visible:outline-ring pointer-coarse:inline-flex pointer-coarse:min-h-(--eg-control-touch) pointer-coarse:items-center"
          [routerLink]="commands"
          [queryParams]="{ node_id: row.id }"
          ><bdi class="wrap-anywhere">{{ row.title }}</bdi></a
        >
      } @else {
        <bdi class="wrap-anywhere">{{ row.title }}</bdi>
      }
    </ng-template>

    <ng-template #requirementCell let-row>
      <span class="grid min-w-0 gap-(--eg-space-1)">
        <bdi class="font-medium wrap-anywhere">{{ row.title }}</bdi>
        @if (row.reference) {
          <bdi class="text-sm text-muted-foreground wrap-anywhere">{{ row.reference }}</bdi>
        }
        @if (base(); as commands) {
          <a
            data-coverage-link
            class="w-fit text-primary underline-offset-4 hover:underline focus-visible:outline-ring pointer-coarse:inline-flex pointer-coarse:min-h-(--eg-control-touch) pointer-coarse:items-center"
            [routerLink]="requirementLink(commands, row.id)"
            [queryParams]="{ panel: 'coverage' }"
            [attr.aria-label]="coverageName(row.title)"
            >{{ copy.coverage }}</a
          >
        }
      </span>
    </ng-template>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-4)' },
})
export class ManualRunSummaryComponent {
  readonly summary = input.required<ManualRunOutcomeSummaryDto | null>();
  readonly status = input.required<Load>();
  readonly error = input<ApiError | null>(null);
  readonly stale = input(false);
  /** The project's authoring route; null until the scope is resolved. */
  readonly base = input<readonly string[] | null>(null);
  readonly refresh = output<void>();

  protected readonly copy = RUN_SUMMARY_COPY;
  protected readonly refreshLabel = MANUAL_RUN_LIST_COPY.refresh;
  protected readonly coverageName = coverageName;
  protected readonly rowId = (row: SummaryRow): string => row.id;

  protected readonly nodeRows = computed<readonly SummaryRow[]>(() =>
    (this.summary()?.features ?? []).map((feature) => ({
      id: feature.feature_node_id,
      title: escapeFormatChars(feature.title),
      reference: null,
      counts: feature.counts,
    })),
  );
  protected readonly requirementRows = computed<readonly SummaryRow[]>(() =>
    (this.summary()?.requirements ?? []).map((requirement) => ({
      id: requirement.requirement_id,
      title: escapeFormatChars(requirement.title),
      reference: requirement.external_ref ? escapeFormatChars(requirement.external_ref) : null,
      counts: requirement.counts,
    })),
  );

  private readonly nodeCell = viewChild<Cell>('nodeCell');
  private readonly requirementCell = viewChild<Cell>('requirementCell');
  protected readonly nodeColumns = computed(() => this.columns(this.copy.node, this.nodeCell()));
  protected readonly requirementColumns = computed(() =>
    this.columns(this.copy.requirement, this.requirementCell()),
  );

  protected requirementLink(base: readonly string[], id: string): readonly string[] {
    return [...base, 'requirements', id];
  }

  private columns(header: string, cell: Cell | undefined): readonly DataTableColumn<SummaryRow>[] {
    return [
      {
        id: 'subject',
        header,
        role: 'identity',
        overflow: 'wrap',
        cell: (row) => row.title,
        ...(cell ? { cellTemplate: cell } : {}),
      },
      ...COUNT_KEYS.map((key) => countColumn(key)),
    ];
  }
}

function countColumn(key: (typeof COUNT_KEYS)[number]): DataTableColumn<SummaryRow> {
  const header = key === 'total' ? MANUAL_RUN_COPY.total : MANUAL_RUN_STATUS_LABELS[key];
  // Cells wrap anywhere, so without its own width a narrow column breaks its heading mid-word.
  const width = `calc(${header.length}ch + var(--eg-space-4) * 2)`;
  return {
    id: key,
    header,
    role: 'number',
    priority: 'primary',
    align: 'end',
    width: { min: width, preferred: width },
    cell: (row) => row.counts[key],
  };
}
