import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  output,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardContent, HlmCardHeader, HlmCardTitle } from '@evidgate/ui/card';
import { DesktopMutationDirective } from '../../../shared/ui/narrow/desktop-mutation.directive';
import { DesktopRequiredNoticeComponent } from '../../../shared/ui/narrow/desktop-required-notice.component';
import {
  InlineFeedbackComponent,
  type InlineFeedbackTone,
} from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { ReportBuilderRoute } from './report-builder-route';
import { requestIdLine } from './report-builder.copy';
import { ReportBuilderStore } from './report-builder.store';
import { REPORT_JOB_COPY } from './report-job.copy';
import { ReportJobStore } from './report-job.store';

/** The progress card of one job; it replaces the form at every width. */
@Component({
  selector: 'app-report-job',
  templateUrl: './report-job.component.html',
  imports: [
    RouterLink,
    HlmButton,
    HlmCard,
    HlmCardContent,
    HlmCardHeader,
    HlmCardTitle,
    DesktopMutationDirective,
    DesktopRequiredNoticeComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
})
export class ReportJobComponent {
  private readonly builder = inject(ReportBuilderStore);
  protected readonly route = inject(ReportBuilderRoute);
  protected readonly store = inject(ReportJobStore);

  /** Discard the draft and start a new report. */
  readonly startOver = output<void>();
  /** Go back to the form to change what is reported. */
  readonly changeSelection = output<void>();
  /** Send the kept draft again as a new request. */
  readonly retryDraft = output<void>();

  protected readonly copy = REPORT_JOB_COPY;
  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');
  protected readonly tone = computed<InlineFeedbackTone>(() => {
    if (this.store.stalled()) return 'info';
    const state = this.store.job()?.state;
    if (state === 'retry') return 'warning';
    if (state === 'failed') return 'destructive';
    return state === 'complete' ? 'success' : 'info';
  });
  protected readonly note = computed(() => {
    if (this.store.stalled()) return this.copy.stalledNote;
    const state = this.store.job()?.state;
    return state === 'pending' || state === 'running' || state === 'retry'
      ? this.copy.waitingNote
      : undefined;
  });
  protected readonly reportLink = computed(() => {
    const job = this.store.job();
    return job?.state === 'complete' && job.report_id
      ? this.route.commands('reports', job.report_id)
      : null;
  });
  protected readonly failureReason = computed(() => {
    const job = this.store.job();
    return job?.state === 'failed' ? (job.failure_reason ?? 'build_failed') : null;
  });
  protected readonly retrying = this.builder.pending;
  /** A retry needs the draft that created this very job; a reload has lost it. */
  protected readonly draftKept = computed(() => this.builder.createdJobId() === this.route.jobId());
  protected readonly errorDetail = computed(() => {
    const id = this.store.error()?.requestId;
    return id ? requestIdLine(id) : undefined;
  });

  constructor() {
    afterRenderEffect(() => {
      const heading = this.heading()?.nativeElement;
      if (!heading || !this.store.focusRequested()) return;
      heading.focus();
      this.store.takeFocus();
    });
  }

  protected checkAgain(): void {
    this.store.checkAgain();
  }
}
