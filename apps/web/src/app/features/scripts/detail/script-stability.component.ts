import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  type TemplateRef,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';

import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { StatusPillComponent } from '../../../shared/ui/chips';
import {
  DataTableComponent,
  type DataTableCellContext,
  type DataTableColumn,
} from '../../../shared/ui/data-table';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import type { ScriptDetail } from '../data/script-model';
import { SCRIPT_DIALOG_COPY } from '../view/script-copy';
import {
  EXCLUSION_REASONS,
  OUTCOME_BADGES,
  RUN_ORIGINS,
  SIGNAL_BADGES,
  SIGNAL_HELP,
} from '../view/script-labels';

type Run = ScriptDetail['stability']['runs'][number];
type Cell = TemplateRef<DataTableCellContext<Run>>;

/** The served signal and the served runs behind it, retries and excluded runs included. */
@Component({
  selector: 'app-script-stability',
  imports: [RouterLink, AbsoluteTimeComponent, StatusPillComponent, DataTableComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-3)', 'data-stability': '' },
  template: `
    <h3 class="m-0 text-base font-semibold">{{ copy.stabilityHeading }}</h3>
    <div class="grid min-w-0 justify-items-start gap-(--eg-space-1)">
      <app-status-pill [tone]="signal().tone" [label]="signal().label" />
      <p class="m-0 max-w-prose text-sm text-muted-foreground">{{ signalHelp() }}</p>
    </div>
    <h4 class="m-0 text-sm font-semibold">{{ copy.attempts }}</h4>
    @if (runs().length === 0) {
      <p class="m-0 text-sm text-muted-foreground" data-no-attempts>{{ copy.noAttempts }}</p>
    } @else {
      <div
        class="min-w-0 max-h-[50dvh] overflow-auto"
        role="region"
        tabindex="0"
        [attr.aria-label]="copy.attempts"
      >
        <app-data-table
          class="[&_.caption]:sr-only"
          [rows]="runs()"
          [columns]="columns()"
          [rowId]="rowId"
          [caption]="copy.attempts"
          [fitToContainer]="true"
        />
      </div>
    }

    <ng-template #buildCell let-row>
      @if (row.test_commit) {
        <code class="text-xs">{{ escape(row.test_commit.slice(0, 8)) }}</code>
      } @else {
        <span class="text-muted-foreground">{{ copy.notReported }}</span>
      }
    </ng-template>
    <ng-template #resultCell let-row>
      @let result = resultOf(row);
      <app-status-pill [tone]="result.tone" [label]="result.label" />
    </ng-template>
    <ng-template #finishedCell let-row>
      <app-absolute-time [value]="row.finished_at" />
    </ng-template>
    <ng-template #runCell let-row>
      @if (runsOpen) {
        <a
          class="font-mono text-xs underline underline-offset-4 pointer-coarse:inline-flex pointer-coarse:min-h-(--eg-control-touch) pointer-coarse:items-center"
          [routerLink]="['/orgs', orgId(), 'projects', projectId(), 'runs', row.run_id]"
          >{{ row.run_id.slice(-8) }}</a
        >
      } @else {
        <code class="text-xs">{{ row.run_id.slice(-8) }}</code>
      }
    </ng-template>
  `,
})
export class ScriptStabilityComponent {
  protected readonly runsOpen = inject(ENTRY_ACTIVE)('runs');
  readonly stability = input.required<ScriptDetail['stability']>();
  readonly orgId = input.required<string>();
  readonly projectId = input.required<string>();

  protected readonly copy = SCRIPT_DIALOG_COPY;
  protected readonly escape = escapeFormatChars;
  protected readonly signal = computed(() => SIGNAL_BADGES[this.stability().signal]);
  protected readonly signalHelp = computed(() => SIGNAL_HELP[this.stability().signal]);
  protected readonly runs = computed(() => this.stability().runs);
  protected readonly rowId = (row: Run) => `${row.run_id}:${row.attempt_no ?? ''}`;

  /** Cell templates receive an untyped row; this is where it meets the served code. */
  protected resultOf(row: Run) {
    return OUTCOME_BADGES[row.outcome];
  }

  private readonly buildCell = viewChild.required<Cell>('buildCell');
  private readonly resultCell = viewChild.required<Cell>('resultCell');
  private readonly finishedCell = viewChild.required<Cell>('finishedCell');
  private readonly runCell = viewChild.required<Cell>('runCell');
  protected readonly columns = computed<readonly DataTableColumn<Run>[]>(() => [
    {
      id: 'attempt',
      header: this.copy.attempt,
      role: 'identity',
      priority: 'primary',
      width: { min: '8ch' },
      cell: (row) => String(row.attempt_no ?? this.copy.notReported),
    },
    {
      id: 'result',
      header: this.copy.result,
      role: 'status',
      priority: 'primary',
      width: { min: 'calc(16ch + var(--eg-space-4) * 2)', preferred: 'max-content' },
      cell: (row) => OUTCOME_BADGES[row.outcome].label,
      cellTemplate: this.resultCell(),
    },
    {
      id: 'reason',
      header: this.copy.detail,
      role: 'text',
      priority: 'primary',
      width: { min: '18ch' },
      cell: (row) => (row.reason ? EXCLUSION_REASONS[row.reason] : this.copy.notReported),
    },
    {
      id: 'build',
      header: this.copy.build,
      role: 'text',
      priority: 'secondary',
      width: { min: '10ch' },
      cell: (row) => row.test_commit?.slice(0, 8) ?? this.copy.notReported,
      cellTemplate: this.buildCell(),
    },
    {
      id: 'origin',
      header: this.copy.origin,
      role: 'text',
      priority: 'secondary',
      width: { min: '10ch' },
      cell: (row) => RUN_ORIGINS[row.run_origin],
    },
    {
      id: 'finished',
      header: this.copy.finished,
      role: 'text',
      priority: 'secondary',
      width: { min: '18ch' },
      cell: (row) => row.finished_at,
      cellTemplate: this.finishedCell(),
    },
    {
      id: 'run',
      header: this.copy.run,
      role: 'text',
      priority: 'secondary',
      width: { min: '10ch' },
      cell: (row) => row.run_id,
      cellTemplate: this.runCell(),
    },
  ]);
}
