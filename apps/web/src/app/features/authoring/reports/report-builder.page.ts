import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  untracked,
} from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { DesktopMutationDirective } from '../../../shared/ui/narrow/desktop-mutation.directive';
import { DesktopRequiredNoticeComponent } from '../../../shared/ui/narrow/desktop-required-notice.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { ForbiddenPatternComponent } from '../../../shared/ui/states/forbidden-pattern.component';
import { LiveStatusComponent } from '../../../shared/ui/states/live-status.component';
import { NotFoundPatternComponent } from '../../../shared/ui/states/not-found-pattern.component';
import { MANUAL_RUN_REFERENCE_COPY, referenceSentence } from '../manual-runs/manual-runs.copy';
import { ReleaseReferenceStore } from '../manual-runs/release-reference.store';
import { ReportBuilderFormComponent } from './report-builder-form.component';
import { ReportBuilderRoute } from './report-builder-route';
import { REPORT_BUILDER_COPY, REPORT_RUN_WORDS } from './report-builder.copy';
import { ReportBuilderStore } from './report-builder.store';
import { ReportJobComponent } from './report-job.component';
import { ReportJobStore } from './report-job.store';
import { ReportManualRunStore } from './report-manual-run.store';
import { selectedCount } from './report-picker.copy';
import { ReportPickerStore } from './report-picker.store';

/**
 * `reports/new`: the create form, or the progress of the job named by `?job=`. `?manual_run_id=`
 * fixes the scope to that one closed manual run.
 */
@Component({
  selector: 'app-report-builder-page',
  templateUrl: './report-builder.page.html',
  providers: [
    ReportBuilderRoute,
    ReportPickerStore,
    ReportManualRunStore,
    ReleaseReferenceStore,
    ReportBuilderStore,
    ReportJobStore,
  ],
  imports: [
    RouterLink,
    ShellIconComponent,
    DesktopMutationDirective,
    DesktopRequiredNoticeComponent,
    PageHeaderComponent,
    SectionHeaderComponent,
    ForbiddenPatternComponent,
    NotFoundPatternComponent,
    LiveStatusComponent,
    ReportBuilderFormComponent,
    ReportJobComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
})
export class ReportBuilderPage {
  private readonly router = inject(Router);
  private readonly activated = inject(ActivatedRoute);
  private readonly picker = inject(ReportPickerStore);
  private readonly manualRun = inject(ReportManualRunStore);
  private readonly release = inject(ReleaseReferenceStore);
  private readonly builder = inject(ReportBuilderStore);
  private readonly job = inject(ReportJobStore);
  protected readonly policy = inject(NarrowMutationPolicy);
  protected readonly route = inject(ReportBuilderRoute);
  protected readonly copy = REPORT_BUILDER_COPY;
  protected readonly ownsPageHeading = this.activated.snapshot.data['pageHeadingLevel'] === 1;

  protected readonly view = computed<'not_found' | 'forbidden' | 'job' | 'form'>(() => {
    const denied = this.job.denied() ?? this.picker.denied() ?? this.builder.denied();
    if (denied) return denied;
    if (!this.route.canRead()) return 'forbidden';
    if (this.route.jobId()) return 'job';
    return this.route.canWrite() ? 'form' : 'forbidden';
  });
  /** One polite region: the job's state changes, or what is selected on the form. */
  protected readonly announcement = computed(() => {
    if (this.view() === 'job') return this.job.headline();
    if (this.view() !== 'form') return '';
    const run = this.manualRun.status();
    if (run === 'ready') return `${this.copy.manualRun}: ${this.manualRun.name()}`;
    if (run !== 'none') return REPORT_RUN_WORDS[run];
    const scopeKind = this.builder.draft().scopeKind;
    if (scopeKind !== 'release') return selectedCount(this.picker.selection(scopeKind).length);
    return this.release.malformed()
      ? MANUAL_RUN_REFERENCE_COPY.invalid
      : referenceSentence(this.release.check(), this.copy.releaseDraft);
  });

  constructor() {
    // Another project or an ended session drops the draft, the rows and the pending requests.
    effect(() => {
      const scope = this.route.scope();
      untracked(() => {
        if (scope) {
          this.picker.open(scope.projectId);
          this.builder.open(scope.projectId);
        } else {
          this.picker.close();
          this.builder.close();
        }
      });
    });
    effect(() => {
      const scope = this.route.scope();
      const runId = this.route.manualRunId();
      untracked(() => {
        if (scope && runId !== null) void this.manualRun.read(scope.projectId, runId);
        else this.manualRun.clear();
      });
    });
    effect(() => {
      const scope = this.route.scope();
      const jobId = this.route.jobId();
      untracked(() => {
        if (scope && jobId) this.job.watch(scope.projectId, jobId);
        else this.job.stop();
      });
    });
  }

  protected async create(): Promise<void> {
    const outcome = await this.builder.submit();
    if (typeof outcome === 'object') await this.follow(outcome.jobId);
  }

  /** A refused retry shows the form again, where the refusal is explained. */
  protected async retryDraft(): Promise<void> {
    if (!this.policy.allowsMutation()) return;
    const outcome = await this.builder.submit();
    if (outcome === 'refused') await this.showJob(null);
    else if (outcome !== 'ignored') await this.follow(outcome.jobId);
  }

  protected async changeSelection(): Promise<void> {
    if (this.builder.createdJobId() !== this.route.jobId()) this.discardDraft();
    await this.showJob(null);
  }

  protected async startOver(): Promise<void> {
    this.discardDraft();
    await this.showJob(null);
  }

  private discardDraft(): void {
    this.builder.startOver();
    this.picker.clear('feature_nodes');
    this.picker.clear('requirements');
    this.picker.setFilter('');
  }

  private async follow(jobId: string): Promise<void> {
    this.job.requestFocus();
    await this.showJob(jobId);
  }

  private async showJob(job: string | null): Promise<void> {
    await this.router.navigate([], {
      relativeTo: this.activated,
      queryParams: { job },
      queryParamsHandling: 'merge',
    });
  }
}
