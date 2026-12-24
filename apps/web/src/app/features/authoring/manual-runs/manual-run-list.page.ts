import { DOCUMENT } from '@angular/common';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  ElementRef,
  inject,
  Injector,
  type TemplateRef,
  untracked,
  viewChild,
} from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import type { ManualRunSummaryDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard } from '@evidgate/ui/card';

import type { StatusTone } from '../../../shared/ui/chips/status-pill.component';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { RetryAfterComponent } from '../../../shared/ui/conflict';
import type {
  DataTableCellContext,
  DataTableColumn,
} from '../../../shared/ui/data-table/data-table-column';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { DataTableComponent } from '../../../shared/ui/data-table/data-table.component';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import { ForbiddenPatternComponent } from '../../../shared/ui/states/forbidden-pattern.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { AuthoringSectionNavComponent } from '../reports/reports-nav.component';
import { ManualRunCountsComponent } from './manual-run-counts.component';
import { ManualRunListStore } from './manual-run-list.store';
import { ManualRunsRoute } from './manual-runs-route';
import {
  MANUAL_RUN_COPY,
  MANUAL_RUN_LIST_COPY,
  MANUAL_RUN_STATE_LABELS,
  MANUAL_RUN_STATE_TONES,
} from './manual-runs.copy';

type Cell = TemplateRef<DataTableCellContext<ManualRunSummaryDto>>;

/** `manual-runs`: the project's manual runs, newest first. */
@Component({
  selector: 'app-manual-run-list-page',
  templateUrl: './manual-run-list.page.html',
  providers: [ManualRunsRoute, ManualRunListStore],
  imports: [
    RouterLink,
    HlmButton,
    HlmCard,
    AbsoluteTimeComponent,
    RetryAfterComponent,
    DataTableComponent,
    DataTablePagerComponent,
    PageHeaderComponent,
    ForbiddenPatternComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    StatusPillComponent,
    ShellIconComponent,
    AuthoringSectionNavComponent,
    ManualRunCountsComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-5)' },
})
export class ManualRunListPage {
  protected readonly store = inject(ManualRunListStore);
  protected readonly route = inject(ManualRunsRoute);
  private readonly router = inject(Router);
  private readonly document = inject(DOCUMENT);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  protected readonly copy = MANUAL_RUN_COPY;
  protected readonly listCopy = MANUAL_RUN_LIST_COPY;
  protected readonly escape = escapeFormatChars;

  protected readonly base = computed(() => this.route.commands());
  protected readonly newLink = computed(() => this.route.commands('manual-runs', 'new'));
  /** A list the server refuses has nothing to refresh or add to. */
  protected readonly showActions = computed(
    () => this.route.canRead() && this.store.loadError()?.kind !== 'forbidden',
  );
  protected readonly status = computed(() => {
    const status = this.store.status();
    return status === 'idle' ? 'loading' : status;
  });
  /** A later page can be empty without the list being empty; it keeps its pager. */
  protected readonly empty = computed(
    () => this.store.rows().length === 0 && this.store.page() === 1,
  );
  /** The empty state then holds the one primary action. */
  protected readonly emptyOffersStart = computed(
    () => this.status() === 'ready' && this.empty() && this.route.canWrite(),
  );
  protected readonly retryAfterPage = computed(() => {
    const failure = this.store.pageError();
    return failure?.kind === 'rate_limited' ||
      (failure?.kind === 'unavailable' && failure.retryAfterSeconds !== null)
      ? failure
      : null;
  });

  // Cell template contexts are untyped; these keep the state lookups checked.
  protected stateLabel(run: ManualRunSummaryDto): string {
    return MANUAL_RUN_STATE_LABELS[run.state];
  }

  protected stateTone(run: ManualRunSummaryDto): StatusTone {
    return MANUAL_RUN_STATE_TONES[run.state];
  }

  private readonly nameCell = viewChild.required<Cell>('nameCell');
  private readonly stateCell = viewChild.required<Cell>('stateCell');
  private readonly resultsCell = viewChild.required<Cell>('resultsCell');
  private readonly openedCell = viewChild.required<Cell>('openedCell');
  private readonly closedCell = viewChild.required<Cell>('closedCell');
  protected readonly columns = computed<readonly DataTableColumn<ManualRunSummaryDto>[]>(() => [
    {
      id: 'name',
      header: this.copy.name,
      role: 'identity',
      overflow: 'wrap',
      width: { min: '16ch' },
      cell: (row) => row.name,
      cellTemplate: this.nameCell(),
    },
    {
      id: 'build',
      header: this.copy.build,
      overflow: 'wrap',
      width: { min: '12ch' },
      cell: (row) => escapeFormatChars(row.build_label),
    },
    {
      id: 'state',
      header: this.copy.state,
      cell: (row) => this.stateLabel(row),
      cellTemplate: this.stateCell(),
    },
    {
      id: 'results',
      header: this.copy.results,
      overflow: 'wrap',
      width: { min: '20ch' },
      cell: (row) => String(row.case_count),
      cellTemplate: this.resultsCell(),
    },
    {
      id: 'release',
      header: this.copy.release,
      overflow: 'wrap',
      cell: (row) => (row.release_id ? this.copy.releaseBound : this.copy.releaseUnbound),
    },
    {
      id: 'opened',
      header: this.copy.opened,
      role: 'date',
      overflow: 'wrap',
      cell: (row) => row.created_at,
      cellTemplate: this.openedCell(),
    },
    {
      id: 'closed',
      header: this.copy.closedAt,
      role: 'date',
      overflow: 'wrap',
      cell: (row) => row.closed_at ?? this.listCopy.notClosed,
      cellTemplate: this.closedCell(),
    },
  ]);
  protected readonly rowId = (row: ManualRunSummaryDto): string => row.run_id;

  constructor() {
    effect(() => {
      const project = this.route.scope()?.projectId ?? null;
      untracked(() => void this.store.open(project));
    });
  }

  protected runLink(runId: string): readonly string[] | null {
    return this.route.commands('manual-runs', runId);
  }

  protected start(): void {
    const link = this.newLink();
    if (link && this.route.canWrite()) void this.router.navigate(link);
  }

  /** A refused list removes the Refresh button, so the state replacing it takes the focus. */
  protected async refresh(): Promise<void> {
    await this.store.refresh();
    if (this.store.loadError()?.kind !== 'forbidden') return;
    afterNextRender(() => this.focusRefusal(), { injector: this.injector });
  }

  private focusRefusal(): void {
    const active = this.document.activeElement;
    if (active && active !== this.document.body) return;
    const panel = this.host.nativeElement.querySelector<HTMLElement>(
      'app-request-state app-forbidden-pattern',
    );
    panel?.setAttribute('tabindex', '-1');
    panel?.focus();
  }
}
