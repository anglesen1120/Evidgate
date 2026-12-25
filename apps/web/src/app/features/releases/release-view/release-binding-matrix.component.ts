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
import { DecisionChipComponent } from '../../../shared/ui/verdict';
import type { ComponentView } from '../data/release-model';
import { ReleaseReturnFocusDirective } from '../data/release-return-focus.directive';
import { RELEASE_COPY } from './release-view-copy';
import {
  componentReasons,
  componentStatus,
  needsContext,
  runQuery,
  shortId,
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
  protected readonly columns = computed<readonly DataTableColumn<ComponentView>[]>(() => [
    {
      id: 'component',
      header: this.copy.component,
      role: 'identity',
      priority: 'primary',
      width: { min: '14ch' },
      cell: (row) => row.componentKey,
      cellTemplate: this.componentCell(),
    },
    {
      id: 'build',
      header: this.copy.build,
      role: 'text',
      priority: 'primary',
      width: { min: '18ch' },
      cell: (row) => row.digest ?? this.copy.noDigest,
      cellTemplate: this.buildCell(),
    },
    {
      id: 'runs',
      header: this.copy.runs,
      role: 'text',
      priority: 'primary',
      width: { min: '18ch' },
      cell: (row) => row.boundRuns.map((run) => run.runId).join(', ') || this.copy.noBoundRun,
      cellTemplate: this.runsCell(),
    },
    {
      id: 'status',
      header: this.copy.status,
      role: 'text',
      priority: 'primary',
      width: { min: '24ch' },
      cell: (row) => componentStatus(row)?.label ?? this.copy.noneStored,
      cellTemplate: this.statusCell(),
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
