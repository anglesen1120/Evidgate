import { DOCUMENT } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  linkedSignal,
  LOCALE_ID,
  output,
  untracked,
  TemplateRef,
  viewChild,
} from '@angular/core';
import { RowActionComponent } from '../../data-table/row-action.component';
import { HlmCard, HlmCardTitle } from '@evidgate/ui/card';
import { DataTableComponent } from '../../data-table/data-table.component';
import type { ApiError } from '../../../../core/http/api-error';
import { formatDuration } from '../../../time/format-duration';
import { middleTruncate } from '../../values/middle-truncate';
import { StatusPillComponent, type StatusTone } from '../../chips/status-pill.component';
import { EmptyPatternComponent } from '../../states/empty-pattern.component';
import { ErrorPatternComponent } from '../../states/error-pattern.component';
import { LoadingPatternComponent } from '../../states/loading-pattern.component';
import { CopyValueButtonComponent } from '../../values/copy-value-button.component';
import { DataTableValueComponent } from '../../data-table/data-table-value.component';
import type { DataTableCellContext, DataTableColumn } from '../../data-table/data-table-column';
import { NumberValueComponent } from '../../values/number-value.component';
import { escapeFormatChars } from '../../values/ref-name-display';
import { attemptAnchorId } from '../../../run/run-evidence-anchors';
import { RUN_DETAIL_NOT_PROVIDED, runValueLabel } from '../../../run/run-value-label';
import { groupAttempts } from '../../../run/attempt-groups';
import { DataTablePagerComponent } from '../../data-table/data-table-pager.component';
import type { AttemptRow } from '../../../run/attempt-summary';

interface AttemptEntry {
  readonly attempt: AttemptRow;
  readonly anchor: string;
}
type AttemptCell = TemplateRef<DataTableCellContext<AttemptEntry>>;

@Component({
  selector: 'app-attempts-table',
  imports: [
    StatusPillComponent,
    EmptyPatternComponent,
    ErrorPatternComponent,
    LoadingPatternComponent,
    RowActionComponent,
    DataTablePagerComponent,
    HlmCard,
    HlmCardTitle,
    DataTableComponent,
    CopyValueButtonComponent,
    DataTableValueComponent,
    NumberValueComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './attempts-table.component.html',
  host: { class: 'block min-w-0 text-foreground wrap-anywhere [&_p]:m-0' },
})
export class AttemptsTableComponent {
  private readonly locale = inject(LOCALE_ID);

  private readonly document = inject(DOCUMENT);

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly attempts = input.required<AttemptRow[] | null>();
  protected readonly sectionSize = 'section' as const;
  /** The first page's request state; `ready` with `null` attempts is the unavailable state. */
  readonly status = input<'loading' | 'ready' | 'error'>('ready');
  /** The first page's failure (`status` = error) or the failed follow-up page (`ready`). */
  readonly error = input<ApiError | null>(null);
  /** True while `next_cursor` names a further page of the keyset. */
  readonly hasMore = input(false);
  /** False for a caller that shows the first page only and links to the rest. */
  readonly paging = input(true);
  readonly loadingMore = input(false);
  readonly page = input(1);
  readonly pageSize = input(20);
  readonly inspect = output<AttemptRow>();
  readonly retry = output<void>();
  readonly next = output<void>();
  readonly previous = output<void>();
  readonly pageSizeChange = output<number>();
  /** Every wire row carries `healing_candidate: null` until 08.3.1: shown unavailable, not "none". */
  protected readonly healingUnavailable = computed(
    () => !(this.attempts() ?? []).some((attempt) => attempt.healingCandidate),
  );
  protected readonly display = escapeFormatChars;
  /** Both ends stay: ids minted in one run share their leading time bits. */
  protected shortId(attemptId: string): string {
    return middleTruncate(this.display(attemptId), 13);
  }
  protected idLabel(attempt: AttemptRow): string {
    return $localize`:@@shared.run.attempts.id-label:ID of attempt ${attempt.attemptNo}:number: of ${this.display(attempt.executionKey)}:execution:`;
  }
  protected readonly valueLabel = runValueLabel;
  protected readonly orderedRows = computed(() =>
    groupAttempts(this.attempts() ?? []).flatMap((group) =>
      group.attempts.map((attempt) => ({
        attempt,
        anchor: attemptAnchorId(attempt.executionKey, attempt.attemptNo),
      })),
    ),
  );
  protected readonly rowId = (entry: AttemptEntry) => entry.anchor;
  private readonly identityCell = viewChild.required<AttemptCell>('identityCell');
  private readonly actionCell = viewChild.required<AttemptCell>('actionCell');
  private readonly rawCell = viewChild.required<AttemptCell>('rawCell');
  private readonly statusCell = viewChild.required<AttemptCell>('statusCell');
  private readonly durationCell = viewChild.required<AttemptCell>('durationCell');
  private readonly artifactCell = viewChild.required<AttemptCell>('artifactCell');
  protected readonly columns = computed<readonly DataTableColumn<AttemptEntry>[]>(() => [
    {
      id: 'execution',
      header: this.copy.execution,
      role: 'identity',
      kind: 'identifier',
      cell: (row) => row.attempt.executionKey,
      cellTemplate: this.identityCell(),
    },
    {
      id: 'raw',
      header: this.copy.raw,
      role: 'text',
      priority: 'primary',
      cell: (row) => row.attempt.rawStatus,
      cellTemplate: this.rawCell(),
    },
    {
      id: 'status',
      header: this.copy.normalised,
      role: 'status',
      width: { min: 'calc(14ch + var(--eg-space-4) * 2)' },
      cell: (row) => row.attempt.normalisedStatus,
      cellTemplate: this.statusCell(),
    },
    {
      id: 'duration',
      header: this.copy.duration,
      role: 'number',
      width: { min: 'calc(12ch + var(--eg-space-4) * 2)' },
      cell: (row) => formatDuration(row.attempt.durationMs, this.locale) ?? this.copy.notProvided,
      cellTemplate: this.durationCell(),
    },
    {
      id: 'artifacts',
      header: this.copy.artifacts,
      role: 'number',
      width: { min: 'calc(12ch + var(--eg-space-4) * 2)' },
      cell: (row) => row.attempt.artifactCount ?? this.copy.notProvided,
      cellTemplate: this.artifactCell(),
    },
    {
      id: 'actions',
      header: this.copy.actions,
      role: 'actions',
      width: { min: 'calc(10ch + var(--eg-space-4) * 2)' },
      priority: 'secondary',
      cell: ({ attempt }) =>
        $localize`:@@shared.run.attempts.view:View attempt ${attempt.attemptNo}:number:: ${this.display(attempt.executionKey)}:execution:`,
      cellTemplate: this.actionCell(),
    },
  ]);
  protected readonly copy = {
    title: $localize`:@@shared.run.attempts.title:Attempts`,
    scrollRegion: $localize`:@@shared.run.attempts.scroll-region:Attempts table`,
    serverOrder: $localize`:@@shared.run.attempts.server-order:Server order: execution key ascending, then attempt number ascending.`,
    execution: $localize`:@@shared.run.attempts.execution:Execution`,
    attempt: $localize`:@@shared.run.attempts.attempt:Attempt`,
    raw: $localize`:@@shared.run.attempts.raw:Raw status`,
    normalised: $localize`:@@shared.run.attempts.normalised:Normalised status`,
    duration: $localize`:@@shared.run.attempts.duration:Duration`,
    artifacts: $localize`:@@shared.run.attempts.artifacts:Artifacts`,
    healing: $localize`:@@shared.run.attempts.healing-candidates:Healing candidates`,
    notProvided: RUN_DETAIL_NOT_PROVIDED,
    loadingMore: $localize`:@@shared.run.attempts.page-loading:Loading attempts page`,
    moreLoaded: $localize`:@@shared.run.attempts.page-loaded:Attempts page loaded`,
    empty: $localize`:@@shared.run.attempts.empty:No attempts recorded`,
    actions: $localize`:@@shared.run.attempts.actions:Actions`,
  };
  private readonly tableRegion = viewChild<ElementRef<HTMLElement>>('tableRegion');
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');
  /** The control whose activation started a read; the render that settles it can remove it. */
  private focusAnchor: HTMLElement | null = null;
  private restoreFocusPending = false;
  private restoreKind: 'page' | 'retry' = 'page';
  /**
   * Follow-up page phases: `loading` while one is fetched, `done` for the settled read that
   * kept rows. A failed read reports through the error panel's own alert, not as a completion.
   */
  private readonly followUpPhase = linkedSignal<
    { loading: boolean; failed: boolean },
    'idle' | 'loading' | 'done'
  >({
    source: computed(() => ({ loading: this.loadingMore(), failed: this.error() !== null })),
    computation: (next, previous) => {
      if (next.loading) return 'loading';
      if (previous?.value !== 'loading') return previous?.value ?? 'idle';
      return next.failed ? 'idle' : 'done';
    },
  });
  /** A live region kept out of the busy region: AT defers changes inside `aria-busy`. */
  protected readonly followUpStatus = computed(() => {
    switch (this.followUpPhase()) {
      case 'done':
        return this.copy.moreLoaded;
      default:
        return '';
    }
  });

  /** Retry can disappear before the next page settles. */
  private readonly presentControls = computed(() => ({
    failure: this.error() !== null,
    loading: this.loadingMore(),
  }));

  constructor() {
    // A retry removes its focused control while loading; preserve the visitor's place.
    afterRenderEffect(() => {
      const present = this.presentControls();
      untracked(() => {
        if (!this.restoreFocusPending) return;
        if (this.restoreKind === 'page' ? present.loading : present.failure) return;
        const anchor = this.focusAnchor;
        if (anchor !== null && anchor.isConnected && !anchor.matches(':disabled')) return;
        this.restoreFocusPending = false;
        this.focusAnchor = null;
        const active: unknown = this.document.activeElement;
        // A removed control can still be `activeElement` in a test environment, and the browser
        // leaves it on `body` or `documentElement`: all of those are the same loss (see turnPage).
        if (
          active instanceof HTMLElement &&
          active !== this.document.body &&
          active !== this.document.documentElement &&
          active.isConnected
        ) {
          return;
        }
        this.focusTarget().focus();
      });
    });
  }

  protected inspectAttempt(attempt: AttemptRow, opener: HTMLElement): void {
    // Pointer activation does not focus native buttons on every browser. Give Helm a restore target.
    opener.focus({ preventScroll: true });
    this.inspect.emit(attempt);
  }

  protected requestPage(forward: boolean): void {
    this.armFocusRestore('page');
    (forward ? this.next : this.previous).emit();
  }

  protected requestFollowUpRetry(): void {
    this.armFocusRestore('retry');
    this.retry.emit();
  }

  protected requestFirstPageRetry(): void {
    this.armFocusRestore('retry');
    this.retry.emit();
  }

  /** Arms the restore for the control that asked: only a control inside this panel that actually
   * holds focus is handed off, so a pointer press that never moved focus leaves the place alone. */
  private armFocusRestore(kind: 'page' | 'retry'): void {
    const active: unknown = this.document.activeElement;
    this.focusAnchor =
      active instanceof HTMLElement && this.host.nativeElement.contains(active) ? active : null;
    this.restoreKind = kind;
    this.restoreFocusPending = this.focusAnchor !== null;
  }

  /** A removed Retry or disabled navigation control hands focus to the surviving table region. */
  private focusTarget(): HTMLElement {
    const region = this.tableRegion()?.nativeElement;
    if (region !== undefined && region.isConnected) return region;
    return this.heading().nativeElement;
  }

  protected tone(status: string): StatusTone {
    switch (status) {
      case 'passed':
        return 'success';
      case 'failed':
      case 'timed_out':
      case 'error':
        return 'danger';
      case 'blocked':
        return 'warning';
      default:
        return 'neutral';
    }
  }

  protected knownStatus(status: string): boolean {
    return ['passed', 'failed', 'skipped', 'timed_out', 'error', 'blocked'].includes(status);
  }

  protected knownArtifactCount(count: number | null | undefined): boolean {
    return typeof count === 'number' && Number.isInteger(count) && count >= 0;
  }
}
