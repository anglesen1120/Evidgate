// The files stored for one run, or for one attempt of it, with the two ways to read one. It loads
// when it is shown; the hosting card or dialog owns the heading.

import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  LOCALE_ID,
  type TemplateRef,
  viewChild,
} from '@angular/core';
import type { RunArtifact } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';

import { StatusPillComponent } from '../ui/chips/status-pill.component';
import type { DataTableCellContext, DataTableColumn } from '../ui/data-table/data-table-column';
import { DataTablePagerComponent } from '../ui/data-table/data-table-pager.component';
import { DataTableComponent } from '../ui/data-table/data-table.component';
import { EmptyPatternComponent } from '../ui/states/empty-pattern.component';
import { ErrorPatternComponent } from '../ui/states/error-pattern.component';
import { ForbiddenPatternComponent } from '../ui/states/forbidden-pattern.component';
import { InlineFeedbackComponent } from '../ui/states/inline-feedback.component';
import { LiveStatusComponent } from '../ui/states/live-status.component';
import { LoadingPatternComponent } from '../ui/states/loading-pattern.component';
import { CopyableIdentifierComponent } from '../ui/values/copyable-identifier.component';
import { formatBytes } from '../ui/values/format-bytes';
import { middleTruncate } from '../ui/values/middle-truncate';
import { KIND_LABELS, REASONS, RUN_FILES_COPY, STATES } from './run-files.copy';
import { RunFilesStore } from './run-files.store';

type FileCell = TemplateRef<DataTableCellContext<RunArtifact>>;

@Component({
  selector: 'app-run-files',
  imports: [
    CopyableIdentifierComponent,
    DataTableComponent,
    DataTablePagerComponent,
    EmptyPatternComponent,
    ErrorPatternComponent,
    ForbiddenPatternComponent,
    HlmButton,
    InlineFeedbackComponent,
    LiveStatusComponent,
    LoadingPatternComponent,
    StatusPillComponent,
  ],
  providers: [RunFilesStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-4)' },
  templateUrl: './run-files.component.html',
})
export class RunFilesComponent {
  protected readonly store = inject(RunFilesStore);
  private readonly locale = inject(LOCALE_ID);

  readonly runId = input.required<string>();
  /** With `attemptNo`, only that attempt's files; without both, every file of the run. */
  readonly executionKey = input<string | null>(null);
  readonly attemptNo = input<number | null>(null);
  /** The level of a failure's heading: one below the heading the host put above this list. */
  readonly headingLevel = input<3 | 4>(3);

  protected readonly copy = RUN_FILES_COPY;
  protected readonly oneAttempt = computed(() => this.executionKey() !== null);
  protected readonly announcement = computed(() => {
    const kind = this.store.announcement();
    return kind === null ? '' : this.copy[kind];
  });
  protected readonly rowId = (file: RunArtifact) => file.artifact_id;

  private readonly fileCell = viewChild.required<FileCell>('fileCell');
  private readonly attemptCell = viewChild.required<FileCell>('attemptCell');
  private readonly stateCell = viewChild.required<FileCell>('stateCell');
  private readonly accessCell = viewChild.required<FileCell>('accessCell');
  protected readonly columns = computed<readonly DataTableColumn<RunArtifact>[]>(() => [
    {
      id: 'file',
      header: this.copy.file,
      role: 'identity',
      overflow: 'wrap',
      cell: (file) => this.kindLabel(file),
      cellTemplate: this.fileCell(),
    },
    ...(this.oneAttempt()
      ? []
      : [
          {
            id: 'attempt',
            header: this.copy.attempt,
            role: 'text' as const,
            // Room for the shortened key and its two buttons; narrower, only an ellipsis is left.
            width: { min: 'calc(28ch + var(--eg-space-4) * 2)' },
            cell: (file: RunArtifact) => file.execution_key ?? this.copy.runLevel,
            cellTemplate: this.attemptCell(),
          },
        ]),
    {
      id: 'state',
      header: this.copy.state,
      role: 'status',
      cell: (file) => this.stateOf(file).label,
      cellTemplate: this.stateCell(),
    },
    {
      id: 'size',
      header: this.copy.size,
      role: 'number',
      // Keeps the two-word Vietnamese header on one line.
      width: { min: 'calc(12ch + var(--eg-space-4) * 2)' },
      cell: (file) => this.size(file),
    },
    {
      id: 'access',
      header: this.copy.access,
      role: 'actions',
      // Room for the two buttons side by side and for the permission sentence in two lines.
      width: { min: 'calc(32ch + var(--eg-space-4) * 2)' },
      cell: (file) => this.reason(file),
      cellTemplate: this.accessCell(),
    },
  ]);

  constructor() {
    this.store.connect(
      computed(() => ({
        runId: this.runId(),
        executionKey: this.executionKey(),
        attemptNo: this.attemptNo(),
      })),
    );
  }

  protected kindLabel(file: RunArtifact): string {
    return KIND_LABELS[file.kind] ?? file.kind;
  }

  /** What tells one row's buttons from another's when they are read out on their own. */
  protected actionName(action: string, file: RunArtifact): string {
    return `${action}: ${this.kindLabel(file)} ${middleTruncate(file.artifact_id, 13)}`;
  }

  protected stateOf(file: RunArtifact) {
    return STATES[file.state];
  }

  protected reason(file: RunArtifact): string {
    if (file.unavailable_reason === null) return '';
    return REASONS[file.unavailable_reason] ?? this.copy.unavailable;
  }

  private size(file: RunArtifact): string {
    if (file.content_gated) return this.copy.withheld;
    return file.bytes === null ? this.copy.noSize : formatBytes(file.bytes, this.locale);
  }
}
