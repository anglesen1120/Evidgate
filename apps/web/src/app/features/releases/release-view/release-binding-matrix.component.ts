import {
  ChangeDetectionStrategy,
  Component,
  computed,
  input,
  output,
  type TemplateRef,
  viewChild,
} from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardContent, HlmCardHeader } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';

import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { StatusPillComponent } from '../../../shared/ui/chips';
import {
  DataTableComponent,
  type DataTableCellContext,
  type DataTableColumn,
} from '../../../shared/ui/data-table';
import { SectionHeaderComponent } from '../../../shared/ui/page-header';
import { EmptyPatternComponent } from '../../../shared/ui/states';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import {
  DecisionChipComponent,
  EvidenceBadgeComponent,
  OutcomePillComponent,
} from '../../../shared/ui/verdict';
import type { ComponentView } from '../data/release-model';
import { ReleaseReturnFocusDirective } from '../data/release-return-focus.directive';
import { RELEASE_COPY } from './release-view-copy';
import {
  componentReasons,
  componentStatus,
  EVIDENCE_STATE_WORDS,
  needsContext,
  runQuery,
  shortId,
  staleState,
  type DecisionAvailability,
} from './release-view-facts';

type Cell = TemplateRef<DataTableCellContext<ComponentView>>;

@Component({
  selector: 'app-release-binding-matrix',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    AbsoluteTimeComponent,
    NgTemplateOutlet,
    RouterLink,
    HlmButton,
    HlmCard,
    HlmCardContent,
    HlmCardHeader,
    HlmInput,
    HlmLabel,
    StatusPillComponent,
    DataTableComponent,
    SectionHeaderComponent,
    EmptyPatternComponent,
    CopyableIdentifierComponent,
    DecisionChipComponent,
    EvidenceBadgeComponent,
    OutcomePillComponent,
    ReleaseReturnFocusDirective,
  ],
  host: { class: 'block min-w-0 wrap-anywhere' },
  templateUrl: './release-binding-matrix.component.html',
})
export class ReleaseBindingMatrixComponent {
  readonly releaseId = input.required<string>();
  readonly components = input.required<readonly ComponentView[]>();
  readonly availability = input.required<DecisionAvailability>();
  /** When the stored decision was written; null while pending or unread. */
  readonly evaluatedAt = input<string | null>(null);
  readonly filter = input('');
  readonly filterChanged = output<string>();
  readonly inspect = output<string>();

  protected readonly copy = RELEASE_COPY;
  protected readonly escape = escapeFormatChars;
  protected readonly shortId = shortId;
  protected readonly status = componentStatus;
  protected readonly reasons = componentReasons;
  protected readonly inContext = needsContext;
  protected readonly stale = staleState;
  /**
   * The word for a judged component's evidence; null when there is nothing to say about it. A
   * label-only component can have no run at all, which its status already says.
   */
  protected readonly freshness = (row: ComponentView) => {
    const evaluation = row.evaluation;
    if (!evaluation || evaluation.status === 'manual') return null;
    return row.labelOnly && evaluation.evidenceState === 'no_run'
      ? null
      : EVIDENCE_STATE_WORDS[evaluation.evidenceState];
  };
  protected readonly runQuery = runQuery;
  protected readonly rowId = (row: ComponentView) => row.componentKey;
  protected readonly selected = computed(() => {
    const needle = this.filter().trim().toLowerCase();
    if (needle === '') return this.components();
    return this.components().filter((row) =>
      [row.componentKey, row.label, row.digest].some((value) =>
        value?.toLowerCase().includes(needle),
      ),
    );
  });

  private readonly componentCell = viewChild.required<Cell>('componentCell');
  private readonly buildCell = viewChild.required<Cell>('buildCell');
  private readonly runsCell = viewChild.required<Cell>('runsCell');
  private readonly statusCell = viewChild.required<Cell>('statusCell');
  private readonly decisionCell = viewChild.required<Cell>('decisionCell');
  private readonly freshnessCell = viewChild.required<Cell>('freshnessCell');
  private readonly completenessCell = viewChild.required<Cell>('completenessCell');
  private readonly outcomeCell = viewChild.required<Cell>('outcomeCell');
  protected readonly columns = computed<readonly DataTableColumn<ComponentView>[]>(() => [
    {
      id: 'component',
      header: this.copy.component,
      role: 'identity',
      priority: 'primary',
      width: { min: '13ch' },
      cell: (row) => row.componentKey,
      cellTemplate: this.componentCell(),
    },
    {
      id: 'build',
      header: this.copy.build,
      role: 'text',
      priority: 'primary',
      width: { min: '16ch' },
      cell: (row) => row.digest ?? this.copy.noDigest,
      cellTemplate: this.buildCell(),
    },
    {
      id: 'runs',
      header: this.copy.runs,
      role: 'text',
      priority: 'primary',
      width: { min: '16ch' },
      cell: (row) => row.boundRuns.map((run) => run.runId).join(', ') || this.copy.noBoundRun,
      cellTemplate: this.runsCell(),
    },
    {
      id: 'status',
      header: this.copy.status,
      role: 'text',
      priority: 'primary',
      width: { min: '20ch' },
      cell: (row) => componentStatus(row)?.label ?? this.copy.noneStored,
      cellTemplate: this.statusCell(),
    },
    {
      id: 'freshness',
      header: this.copy.freshnessColumn,
      role: 'text',
      priority: 'primary',
      width: { min: '16ch' },
      cell: (row) => this.freshness(row)?.label ?? this.copy.noneStored,
      cellTemplate: this.freshnessCell(),
    },
    {
      id: 'completeness',
      header: this.copy.evidenceCompleteness,
      role: 'status',
      priority: 'primary',
      width: { min: '12ch', preferred: 'auto' },
      cell: (row) => row.evaluation?.completeness ?? this.copy.noneStored,
      cellTemplate: this.completenessCell(),
    },
    {
      id: 'outcome',
      header: this.copy.outcome,
      role: 'status',
      priority: 'primary',
      width: { min: '12ch', preferred: 'auto' },
      cell: (row) => row.evaluation?.outcome ?? this.copy.noneStored,
      cellTemplate: this.outcomeCell(),
    },
    {
      id: 'decision',
      header: this.copy.runDecision,
      role: 'status',
      priority: 'primary',
      width: { min: '14ch', preferred: 'auto' },
      cell: (row) => row.evaluation?.decision ?? this.copy.noneStored,
      cellTemplate: this.decisionCell(),
    },
  ]);

  protected returnKey(component: ComponentView, runId: string): string {
    return `run:${this.releaseId()}:${component.componentKey}:${runId}`;
  }
}
