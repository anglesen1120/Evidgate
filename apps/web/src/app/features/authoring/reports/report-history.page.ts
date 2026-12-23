import { DOCUMENT, formatDate } from '@angular/common';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  ElementRef,
  inject,
  Injector,
  LOCALE_ID,
  type TemplateRef,
  untracked,
  viewChild,
} from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import type { TestReportSummaryDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard } from '@evidgate/ui/card';
import { SessionStore } from '../../../core/session/session.store';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { HashChipComponent } from '../../../shared/ui/chips/hash-chip.component';
import { RetryAfterComponent } from '../../../shared/ui/conflict';
import type {
  DataTableCellContext,
  DataTableColumn,
} from '../../../shared/ui/data-table/data-table-column';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { DataTableComponent } from '../../../shared/ui/data-table/data-table.component';
import { RowActionComponent } from '../../../shared/ui/data-table/row-action.component';
import { DesktopMutationDirective } from '../../../shared/ui/narrow/desktop-mutation.directive';
import { DesktopRequiredNoticeComponent } from '../../../shared/ui/narrow/desktop-required-notice.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import { ForbiddenPatternComponent } from '../../../shared/ui/states/forbidden-pattern.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { AUTHORING_READ, AUTHORING_WRITE } from '../import-export/import-export.copy';
import {
  REPORT_HISTORY_COPY,
  reportLanguageLabel,
  reportScopeLabel,
  viewReportName,
} from './report-history.copy';
import { ReportHistoryStore } from './report-history.store';
import { AuthoringSectionNavComponent } from './reports-nav.component';

type Cell = TemplateRef<DataTableCellContext<TestReportSummaryDto>>;

@Component({
  selector: 'app-report-history-page',
  templateUrl: './report-history.page.html',
  providers: [ReportHistoryStore],
  imports: [
    RouterLink,
    HlmButton,
    HlmCard,
    AbsoluteTimeComponent,
    HashChipComponent,
    RetryAfterComponent,
    DataTableComponent,
    DataTablePagerComponent,
    RowActionComponent,
    DesktopMutationDirective,
    DesktopRequiredNoticeComponent,
    PageHeaderComponent,
    ForbiddenPatternComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    ShellIconComponent,
    AuthoringSectionNavComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-5)' },
})
export class ReportHistoryPage {
  protected readonly store = inject(ReportHistoryStore);
  private readonly session = inject(SessionStore);
  private readonly router = inject(Router);
  private readonly policy = inject(NarrowMutationPolicy);
  private readonly locale = inject(LOCALE_ID);
  private readonly document = inject(DOCUMENT);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  protected readonly copy = REPORT_HISTORY_COPY;

  protected readonly canRead = computed(() => this.session.has(AUTHORING_READ));
  /** A list the server refuses has nothing to refresh or add to. */
  protected readonly showActions = computed(
    () => this.canRead() && this.store.loadError()?.kind !== 'forbidden',
  );
  protected readonly canWrite = computed(() => this.session.has(AUTHORING_WRITE));
  private readonly projectId = computed(() => this.session.currentProject()?.id ?? null);
  protected readonly base = computed(() => {
    const org = this.session.currentOrg()?.id;
    const project = this.projectId();
    return org && project ? ['/orgs', org, 'projects', project, 'authoring'] : null;
  });
  protected readonly newLink = computed(() => {
    const base = this.base();
    return base && [...base, 'reports', 'new'];
  });
  protected readonly status = computed(() => {
    const phase = this.store.phase();
    return phase === 'idle' ? 'loading' : phase;
  });
  /** A later page can be empty without the list being empty; it keeps its pager. */
  protected readonly empty = computed(
    () => this.store.rows().length === 0 && this.store.page() === 1,
  );
  protected readonly canCreate = computed(() => this.canWrite() && this.policy.canMutate());
  /** The empty state then holds the one primary action. */
  protected readonly emptyOffersCreate = computed(
    () => this.status() === 'ready' && this.empty() && this.canCreate(),
  );
  protected readonly retryAfterPage = computed(() => {
    const failure = this.store.pageError();
    return failure?.kind === 'rate_limited' ||
      (failure?.kind === 'unavailable' && failure.retryAfterSeconds !== null)
      ? failure
      : null;
  });

  private readonly createdCell = viewChild.required<Cell>('createdCell');
  private readonly hashCell = viewChild.required<Cell>('hashCell');
  private readonly viewCell = viewChild.required<Cell>('viewCell');
  protected readonly columns = computed<readonly DataTableColumn<TestReportSummaryDto>[]>(() => [
    {
      id: 'created',
      header: this.copy.created,
      role: 'identity',
      overflow: 'wrap',
      cell: (row) => row.created_at,
      cellTemplate: this.createdCell(),
    },
    {
      id: 'scope',
      header: this.copy.scope,
      overflow: 'wrap',
      width: { min: 'calc(14ch + var(--eg-space-4) * 2)' },
      cell: (row) => reportScopeLabel(row.scope_kind),
    },
    {
      id: 'language',
      header: this.copy.language,
      overflow: 'wrap',
      width: { min: 'calc(11ch + var(--eg-space-4) * 2)' },
      cell: (row) => reportLanguageLabel(row.language),
    },
    {
      id: 'hash',
      header: this.copy.contentHash,
      overflow: 'wrap',
      cell: (row) => row.content_hash,
      cellTemplate: this.hashCell(),
    },
    {
      id: 'actions',
      header: this.copy.actions,
      role: 'actions',
      width: { min: 'calc(9ch + var(--eg-space-4) * 2)' },
      cell: () => '',
      cellTemplate: this.viewCell(),
    },
  ]);
  protected readonly rowId = (row: TestReportSummaryDto): string => row.report_id;

  constructor() {
    effect(() => {
      const project = this.canRead() ? this.projectId() : null;
      untracked(() => void this.store.open(project));
    });
  }

  protected reportLink(reportId: string): readonly string[] | null {
    const base = this.base();
    return base && [...base, 'reports', reportId];
  }

  protected viewName(row: TestReportSummaryDto): string {
    return viewReportName(formatDate(row.created_at, 'yyyy-MM-dd HH:mm:ss', this.locale, 'UTC'));
  }

  protected create(): void {
    const link = this.newLink();
    if (link && this.canCreate()) void this.router.navigate(link);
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
