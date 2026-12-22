import { DOCUMENT, formatDate } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  LOCALE_ID,
  signal,
  type OnInit,
  type TemplateRef,
  viewChild,
} from '@angular/core';
import type { TestReportShareDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard } from '@evidgate/ui/card';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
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
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { ReportAnnouncer } from '../../../shared/ui/report-document/report-announcer';
import type { ReportLanguage } from '../../../shared/ui/report-document/report-document';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { ReportShareCreateDialogComponent } from './report-share-create-dialog.component';
import { ReportShareRevokeDialogComponent } from './report-share-revoke-dialog.component';
import { REPORT_SHARE_COPY, REPORT_SHARE_STATUS } from './report-share.copy';
import { ReportShareStore } from './report-share.store';

type Cell = TemplateRef<DataTableCellContext<TestReportShareDto>>;

const TITLE_ID = 'report-share-title';

/** The share links of one report, for a caller who may write the project. */
@Component({
  selector: 'app-report-share',
  templateUrl: './report-share.component.html',
  providers: [ReportShareStore],
  imports: [
    HlmButton,
    HlmCard,
    AbsoluteTimeComponent,
    StatusPillComponent,
    RetryAfterComponent,
    DataTableComponent,
    DataTablePagerComponent,
    RowActionComponent,
    DesktopMutationDirective,
    DesktopRequiredNoticeComponent,
    SectionHeaderComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    ReportShareCreateDialogComponent,
    ReportShareRevokeDialogComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-3)' },
})
export class ReportShareComponent implements OnInit {
  protected readonly store = inject(ReportShareStore);
  private readonly policy = inject(NarrowMutationPolicy);
  private readonly announcer = inject(ReportAnnouncer);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly document = inject(DOCUMENT);
  private readonly locale = inject(LOCALE_ID);
  readonly projectId = input.required<string>();
  readonly reportId = input.required<string>();
  /** The report's language: the reader opens in it. */
  readonly language = input.required<ReportLanguage>();

  protected readonly copy = REPORT_SHARE_COPY;
  protected readonly titleId = TITLE_ID;

  protected readonly creating = signal(false);
  protected readonly revoking = signal<TestReportShareDto | null>(null);
  private opener: HTMLElement | null = null;

  protected readonly status = computed(() => {
    const phase = this.store.phase();
    return phase === 'idle' ? 'loading' : phase;
  });
  /** A later page can be empty without the list being empty; it keeps its pager. */
  protected readonly empty = computed(
    () => this.store.rows().length === 0 && this.store.page() === 1,
  );
  protected readonly retryAfterPage = computed(() => {
    const failure = this.store.pageError();
    return failure?.kind === 'rate_limited' ||
      (failure?.kind === 'unavailable' && failure.retryAfterSeconds !== null)
      ? failure
      : null;
  });
  /** A list the server refuses has nothing to add to. */
  protected readonly canCreate = computed(() => {
    const kind = this.store.loadError()?.kind;
    return kind !== 'forbidden' && kind !== 'not_found';
  });

  private readonly statusCell = viewChild.required<Cell>('statusCell');
  private readonly createdCell = viewChild.required<Cell>('createdCell');
  private readonly expiresCell = viewChild.required<Cell>('expiresCell');
  private readonly actionCell = viewChild.required<Cell>('actionCell');
  protected readonly columns = computed<readonly DataTableColumn<TestReportShareDto>[]>(() => [
    {
      id: 'status',
      header: this.copy.status,
      role: 'identity',
      overflow: 'wrap',
      cell: (row) => this.statusOf(row).label,
      cellTemplate: this.statusCell(),
    },
    {
      id: 'created',
      header: this.copy.created,
      role: 'date',
      overflow: 'wrap',
      cell: (row) => row.created_at,
      cellTemplate: this.createdCell(),
    },
    {
      id: 'expires',
      header: this.copy.expires,
      role: 'date',
      overflow: 'wrap',
      cell: (row) => row.expires_at,
      cellTemplate: this.expiresCell(),
    },
    {
      id: 'actions',
      header: this.copy.actions,
      role: 'actions',
      mutates: true,
      width: { min: 'calc(9ch + var(--eg-space-4) * 2)' },
      cell: () => '',
      cellTemplate: this.actionCell(),
    },
  ]);
  protected readonly rowId = (row: TestReportShareDto): string => row.share_id;

  ngOnInit(): void {
    void this.store.open(this.projectId(), this.reportId());
  }

  protected statusOf(row: TestReportShareDto) {
    return REPORT_SHARE_STATUS[row.status];
  }

  protected revokeName(row: TestReportShareDto): string {
    return this.copy.revokeName(
      formatDate(row.created_at, 'yyyy-MM-dd HH:mm:ss', this.locale, 'UTC'),
    );
  }

  protected openCreate(): void {
    if (!this.policy.allowsMutation() || !this.canCreate()) return;
    this.rememberOpener();
    this.creating.set(true);
  }

  protected openRevoke(row: TestReportShareDto): void {
    if (!this.policy.allowsMutation() || row.status !== 'active') return;
    this.rememberOpener();
    this.revoking.set(row);
  }

  protected createClosed(): void {
    this.creating.set(false);
    this.restoreFocus();
  }

  protected revokeClosed(revoked: boolean): void {
    this.revoking.set(null);
    if (revoked) this.announcer.message.set(this.copy.revoked);
    this.restoreFocus();
  }

  private rememberOpener(): void {
    const active = this.document.activeElement;
    this.opener = active instanceof HTMLElement ? active : null;
  }

  /** A revoked row loses its button, so the section heading takes the focus it would drop. */
  private restoreFocus(): void {
    if (this.opener?.isConnected) {
      this.opener.focus();
      return;
    }
    const heading = this.host.nativeElement.querySelector<HTMLElement>('#' + TITLE_ID);
    heading?.setAttribute('tabindex', '-1');
    heading?.focus();
  }
}
