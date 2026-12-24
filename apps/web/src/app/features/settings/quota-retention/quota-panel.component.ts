import { NgTemplateOutlet } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  inject,
  TemplateRef,
  viewChild,
  viewChildren,
} from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import type { UsageSummaryMetricDto, UsageSummaryProjectDto } from '@evidgate/sdk';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmTableImports } from '@evidgate/ui/table';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { HlmButton } from '@evidgate/ui/button';
import type { NavIconName } from '../../../shell/nav/nav.models';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { DataTableComponent } from '../../../shared/ui/data-table/data-table.component';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { RowActionComponent } from '../../../shared/ui/data-table/row-action.component';
import type {
  DataTableCellContext,
  DataTableColumn,
} from '../../../shared/ui/data-table/data-table-column';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { LoadingPatternComponent } from '../../../shared/ui/states/loading-pattern.component';
import { NumberValueComponent } from '../../../shared/ui/values/number-value.component';
import { quotaMetricLabel } from './quota-metric-label';
import { QuotaStore } from './quota.store';
import { ErrorReferenceComponent } from '../error-reference.component';
import {
  SettingsPageCountsComponent,
  type SettingsPageCount,
} from '../settings-page-counts.component';
import { RECORD_VIEW_COPY, recordView } from '../record-view/record-view';

type ProjectCell = TemplateRef<DataTableCellContext<UsageSummaryProjectDto>>;

export type QuotaRecord =
  | { readonly key: string; readonly metric: string; readonly row: UsageSummaryMetricDto }
  | { readonly key: string; readonly metric: string; readonly row: UsageSummaryProjectDto };

@Component({
  selector: 'app-quota-panel',
  imports: [
    HlmCardImports,
    HlmDialogImports,
    RowActionComponent,
    CopyableIdentifierComponent,
    HlmTableImports,
    ShellIconComponent,
    NgTemplateOutlet,
    AbsoluteTimeComponent,
    StatusPillComponent,
    DataTableComponent,
    DataTablePagerComponent,
    InlineFeedbackComponent,
    LoadingPatternComponent,
    NumberValueComponent,
    HlmButton,
    ErrorReferenceComponent,
    SettingsPageCountsComponent,
  ],
  templateUrl: './quota-panel.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0', '[attr.data-quota-state]': 'quota.loadState()' },
})
export class QuotaPanelComponent {
  protected readonly quota = inject(QuotaStore);
  private readonly element = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly ownsPageHeading =
    inject(ActivatedRoute, { optional: true })?.snapshot.data['pageHeadingLevel'] === 1;
  protected readonly subsectionLevel = this.ownsPageHeading ? 2 : null;
  protected readonly metricLabel = quotaMetricLabel;
  protected readonly projectMetrics = computed(() =>
    this.quota.usageSummary()?.metrics.filter((metric) => metric.projects.length > 0),
  );
  protected readonly projectCount = computed(() =>
    Math.max(
      0,
      ...(this.quota.usageSummary()?.metrics.map((metric) => metric.projects.length) ?? []),
    ),
  );
  protected readonly recordCopy = RECORD_VIEW_COPY;
  protected readonly quotaRecords = computed<readonly QuotaRecord[]>(() => {
    const summary = this.quota.usageSummary();
    if (!summary) return [];
    return summary.metrics.flatMap((metric): QuotaRecord[] => [
      { key: `metric:${metric.metric}`, metric: metric.metric, row: metric },
      ...metric.projects.map((row) => ({
        key: `project:${metric.metric}:${row.project_id}`,
        metric: metric.metric,
        row,
      })),
    ]);
  });
  protected readonly recordView = recordView<QuotaRecord>({
    kind: 'quota',
    rows: this.quotaRecords,
    idOf: (entry) => entry.key,
    settled: computed(() => this.quota.loadState() === 'ready' && !this.quota.projectPaging()),
    scope: this.quota.orgId,
    root: () => this.element.nativeElement,
    fallback: () => this.element.nativeElement.querySelector<HTMLElement>('#quota-title'),
  });
  private readonly metricValues = viewChildren<TemplateRef<unknown>>('metricValue');
  /** One cell per returned counter, in the order the service sent them. */
  protected readonly counts = computed(() => {
    const templates = this.metricValues();
    return (this.quota.usageSummary()?.metrics ?? []).map((metric, index): SettingsPageCount => {
      const { used, limit } = metric;
      const content = templates[index];
      const label = this.metricLabel(metric.metric);
      return {
        label,
        icon: this.metricIcon(metric.metric),
        hint: '',
        ...(content && { content }),
        ...(used !== null && used >= 0 && limit !== null && limit > 0
          ? { meter: { value: used, maximum: limit, label } }
          : {}),
      };
    });
  });
  protected refresh(): void {
    if (!this.quota.projectPaging()) this.quota.reload();
  }
  protected recordId(metric: string, row: UsageSummaryMetricDto | UsageSummaryProjectDto): string {
    return row.scope === 'project' ? `project:${metric}:${row.project_id}` : `metric:${metric}`;
  }
  protected openMetric(metric: UsageSummaryMetricDto): void {
    this.recordView.open(`metric:${metric.metric}`);
  }
  protected openProject(metric: string, row: UsageSummaryProjectDto): void {
    this.recordView.open(`project:${metric}:${row.project_id}`);
  }
  protected readonly pageSize = 'page' as const;
  protected readonly subsectionSize = 'subsection' as const;
  protected readonly destructive = 'destructive' as const;
  protected readonly off = 'off' as const;
  protected readonly warningTone = 'warning' as const;
  protected readonly dangerTone = 'danger' as const;
  protected readonly projectId = (row: UsageSummaryProjectDto): string => row.project_id;
  private readonly usedCell = viewChild.required<ProjectCell>('usedCell');
  private readonly limitCell = viewChild.required<ProjectCell>('limitCell');
  private readonly stateCell = viewChild.required<ProjectCell>('stateCell');
  protected readonly columns = computed<readonly DataTableColumn<UsageSummaryProjectDto>[]>(() => [
    {
      id: 'project',
      header: this.copy.project,
      role: 'identity',
      kind: 'identifier',
      priority: 'primary',
      cell: (row) => row.project_id,
    },
    {
      id: 'used',
      header: this.copy.used,
      role: 'number',
      cell: (row) => row.used,
      cellTemplate: this.usedCell(),
    },
    {
      id: 'limit',
      header: this.copy.limit,
      role: 'number',
      cell: (row) => row.limit ?? this.copy.unavailable,
      cellTemplate: this.limitCell(),
    },
    {
      id: 'state',
      header: this.copy.recordedState,
      role: 'text',
      priority: 'primary',
      cell: (row) =>
        row.blocked_at ? this.copy.blocked : row.warned_at ? this.copy.warned : this.copy.noAlert,
      cellTemplate: this.stateCell(),
    },
  ]);
  protected readonly copy = {
    view: $localize`:@@settings.row.view:View`,
    actions: $localize`:@@settings.row.actions:Actions`,
    counter: $localize`:@@quota.panel.counter-details:Quota counter`,
    retryAfter: $localize`:@@quota.panel.retry-after-seconds:Retry after (seconds)`,
    counters: $localize`:@@quota.panel.counters:Usage counters`,
    title: $localize`:@@quota.panel.title:Usage and AI credits`,
    description: $localize`:@@quota.panel.description:Review organization usage, quota limits and project retention windows.`,
    loading: $localize`:@@quota.panel.loading:Loading usage summary…`,
    period: $localize`:@@quota.panel.period:Billing period`,
    empty: $localize`:@@quota.panel.empty:No usage counters were supplied for this period.`,
    used: $localize`:@@quota.panel.used:Used`,
    limit: $localize`:@@quota.panel.limit:Limit`,
    unavailable: $localize`:@@quota.panel.unavailable:Unavailable`,
    notMeasured: $localize`:@@quota.panel.not-measured:Not measured yet.`,
    blocked: $localize`:@@quota.panel.blocked:Limit reached`,
    warned: $localize`:@@quota.panel.warned-short:Near limit`,
    warnedAt: $localize`:@@quota.panel.warned-at:Warning recorded`,
    blockedAt: $localize`:@@quota.panel.blocked-at:Block recorded`,
    project: $localize`:@@quota.panel.project:Project`,
    projectCaption: $localize`:@@quota.panel.project-caption:Returned project counters. Organization totals are supplied separately, not calculated from these rows.`,
    recordedState: $localize`:@@quota.panel.recorded-state:Recorded quota state`,
    metric: $localize`:@@quota.panel.metric:Metric`,
    stateDescription: $localize`:@@quota.panel.state-description:Warnings and blocks are reported by the service, not inferred from usage.`,
    noAlert: $localize`:@@quota.panel.no-alert:No alert recorded`,
    incomplete: $localize`:@@quota.panel.incomplete:More project counters exist on the service. All counters returned in this response are available below; this is not the complete organization breakdown.`,
    failed: $localize`:@@quota.panel.summary-unavailable:Usage summary unavailable. Try loading it again.`,
    pageFailed: $localize`:@@quota.panel.project-page-failed:Project page unavailable. The previous page is still shown.`,
    retryPage: $localize`:@@quota.panel.retry-project-page:Retry project page`,
    retry: $localize`:@@quota.panel.retry:Reload usage`,
    refresh: $localize`:@@quota.panel.refresh:Refresh usage`,
    storageTitle: $localize`:@@quota.panel.storage-title:Daily storage counters`,
    storageReason: $localize`:@@quota.panel.storage-reason:Daily storage and egress counters are unavailable because the service does not expose a read for them.`,
    storedBytes: $localize`:@@quota.panel.storage-bytes:Stored bytes`,
    egressBytes: $localize`:@@quota.panel.egress-bytes:Egress bytes`,
  };

  protected readonly viewColumn: DataTableColumn<UsageSummaryProjectDto> = {
    id: 'actions',
    header: this.copy.actions,
    role: 'actions',
    cell: () => this.copy.view,
  };

  constructor() {
    this.quota.load();
  }

  protected metricIcon(metric: string): NavIconName {
    switch (metric) {
      case 'ai_tokens':
        return 'credit';
      case 'artifact_gb_month':
        return 'folder';
      case 'runner_minutes':
      case 'device_minutes':
        return 'play';
      case 'support_hours':
        return 'people';
      default:
        return 'chart';
    }
  }
}
