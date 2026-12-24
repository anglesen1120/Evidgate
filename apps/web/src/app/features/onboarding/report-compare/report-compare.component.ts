// Wizard step 4: the sample run's reports beside what Evidgate counted. Looking at them completes
// nothing; the run's evidence revision marks the step done.

import { DOCUMENT, formatDate } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  ElementRef,
  inject,
  input,
  LOCALE_ID,
  output,
  untracked,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import type { RunStateDto } from '@evidgate/sdk';
import { HlmAlertImports } from '@evidgate/ui/alert';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardTitle } from '@evidgate/ui/card';
import { HlmSelectImports } from '@evidgate/ui/select';

import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import { shortDateFormat } from '../../../shared/time/short-date-format';
import { LoadingPatternComponent } from '../../../shared/ui/states';
import { CopyValueButtonComponent } from '../../../shared/ui/values/copy-value-button.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import {
  casesShownLabel,
  COMPARE_COPY,
  olderLoadedLabel,
  reportLabel,
  verdictOf,
} from './report-compare.copy';
import { ReportCompareStore } from './report-compare.store';
import { ReportComparisonComponent } from './report-comparison.component';
import { ReportDownloadComponent } from './report-download.component';
import { ReportFailureComponent } from './report-failure.component';

type StepState = 'no-run' | 'waiting' | 'no-report' | 'reports';

@Component({
  selector: 'app-onboarding-report-compare',
  imports: [
    RouterLink,
    HlmAlertImports,
    HlmButton,
    HlmCard,
    HlmCardTitle,
    HlmSelectImports,
    LoadingPatternComponent,
    CopyValueButtonComponent,
    ReportComparisonComponent,
    ReportDownloadComponent,
    ReportFailureComponent,
  ],
  providers: [ReportCompareStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './report-compare.component.html',
  host: { class: 'block min-w-0' },
})
export class OnboardingReportCompareComponent {
  protected readonly store = inject(ReportCompareStore);

  private readonly document = inject(DOCUMENT);
  private readonly locale = inject(LOCALE_ID);
  private readonly runsOpen = inject(ENTRY_ACTIVE)('runs');
  private readonly dateTimeFormat = shortDateFormat(this.locale, true);

  readonly orgId = input.required<string>();
  readonly projectId = input.required<string>();
  /** The sample run the wizard already read, if any. */
  readonly sampleRun = input<RunStateDto | null>(null);
  /** The run each time it changes, so the wizard's marks follow it. */
  readonly runObserved = output<RunStateDto | null>();

  protected readonly copy = COMPARE_COPY;
  protected readonly subsectionSize = 'subsection' as const;
  protected readonly selectId = 'onboarding-compare-report';
  protected readonly display = escapeFormatChars;
  protected readonly checking = computed(() => this.store.check() === 'busy');
  protected readonly stepState = computed<StepState>(() => {
    if (this.store.run() === null) return 'no-run';
    if (this.store.reports().length > 0) return 'reports';
    return this.store.settled() ? 'no-report' : 'waiting';
  });
  protected readonly choices = computed(() =>
    this.store.reports().map((report) => ({
      id: report.report_id,
      label: reportLabel(report, this.receivedAt(report.created_at)),
    })),
  );
  protected readonly choiceLabel = (id: string): string =>
    this.choices().find((choice) => choice.id === id)?.label ?? '';
  protected readonly received = computed(() => {
    const report = this.store.selected();
    return report === null ? '' : this.receivedAt(report.created_at);
  });
  protected readonly runLink = computed(() => {
    const run = this.store.run();
    return run === null || !this.runsOpen
      ? null
      : ['/orgs', this.orgId(), 'projects', this.projectId(), 'runs', run.run_id];
  });
  /** Says what changed, never the whole panel; quiet until the first answer. */
  protected readonly announcement = computed(() => {
    if (this.store.phase() !== 'ready') return '';
    if (this.checking()) return this.copy.checkingNow;
    if (this.store.pollError()) return this.copy.pollFailed;
    const running = this.running();
    if (running !== null) return running;
    // A finished action never hides that checking stopped or that a check was answered.
    const quiet = !this.store.stopped() && this.store.check() !== 'done';
    const outcome = quiet ? this.outcome() : null;
    if (outcome !== null) return outcome;
    const title = this.title();
    const status = this.store.stopped() ? `${title}. ${this.copy.stopped}` : title;
    return this.store.check() === 'done' ? `${this.copy.checked} ${status}` : status;
  });

  /** What is being read right now. */
  private readonly running = computed(() => {
    if (this.store.loadingReports()) return this.copy.loadingMoreReports;
    const comparison = this.store.comparison();
    if (comparison?.status === 'loading') return this.copy.loadingComparison;
    return comparison?.loadingMore ? this.copy.loadingMoreCases : null;
  });
  /** What the last read brought, ahead of the step's standing title. */
  private readonly outcome = computed(() => {
    const comparison = this.store.comparison();
    if (comparison?.status === 'error') return this.copy.comparisonFailed;
    if (this.store.olderLoaded()) return olderLoadedLabel(this.store.reports().length);
    const shown = comparison?.cases.length ?? 0;
    return shown > (comparison?.body?.cases.length ?? shown) ? casesShownLabel(shown) : null;
  });
  private olderPending = false;
  private readonly title = computed(() => {
    switch (this.stepState()) {
      case 'no-run':
        return this.copy.noRunTitle;
      case 'waiting':
        return this.copy.waitingTitle;
      case 'no-report':
        return this.copy.noReportTitle;
      default: {
        const body = this.store.comparison()?.body;
        return body ? verdictOf(body).title : this.copy.reportsTitle;
      }
    }
  });
  private readonly root = viewChild.required<ElementRef<HTMLElement>>('root');
  private focused: Element | null = null;
  private observed = '';

  constructor() {
    effect(() => {
      const projectId = this.projectId();
      untracked(() => this.store.start(projectId, this.sampleRun()));
    });
    effect(() => {
      const run = this.store.run();
      const key = run ? `${run.run_id}|${run.state}|${run.current_evidence_revision_id}` : 'none';
      if (key === this.observed || (run === null && this.observed === '')) return;
      this.observed = key;
      untracked(() => this.runObserved.emit(run));
    });
    // A new answer can remove the focused control; keep the visitor's place in the step.
    afterRenderEffect(() => {
      this.stepState();
      this.store.phase();
      this.store.stopped();
      this.store.comparison();
      this.checking();
      const focused = this.focused;
      if (focused === null || focused.isConnected) return;
      this.focused = null;
      const active = this.document.activeElement;
      if (active === null || active === this.document.body) this.root().nativeElement.focus();
    });
    // The last page of reports removes its button; continue at the selector it filled.
    afterRenderEffect(() => {
      const loading = this.store.loadingReports();
      const cursor = this.store.reportsCursor();
      if (!this.olderPending || loading) return;
      this.olderPending = false;
      if (cursor !== null) return;
      const root = this.root().nativeElement;
      const active = this.document.activeElement;
      if (active !== null && !active.contains(root)) return;
      (root.querySelector<HTMLElement>(`#${this.selectId}`) ?? root).focus();
    });
  }

  protected rememberFocus(event: FocusEvent): void {
    this.focused = event.target instanceof Element ? event.target : null;
  }

  protected choose(reportId: unknown): void {
    if (typeof reportId === 'string') this.store.select(reportId);
  }

  protected loadOlder(): void {
    if (this.store.loadingReports() || this.store.waiting()) return;
    this.olderPending = true;
    void this.store.loadMoreReports();
  }

  private receivedAt(createdAt: string): string {
    return `${formatDate(createdAt, this.dateTimeFormat, this.locale, 'UTC')} UTC`;
  }
}
