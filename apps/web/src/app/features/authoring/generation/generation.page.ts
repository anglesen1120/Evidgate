// The generation screen shell: the five in-page stages, the URL-bound run and node, and the three
// signal stores every stage shares. Only an explicit confirm ever asks the server to generate.
import { NgTemplateOutlet } from '@angular/common';
import {
  afterNextRender,
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  ElementRef,
  inject,
  Injector,
  LOCALE_ID,
  resource,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { combineLatest, map } from 'rxjs';
import { HlmAlert, HlmAlertDescription, HlmAlertTitle } from '@evidgate/ui/alert';
import { HlmButton } from '@evidgate/ui/button';
import { HlmIcon } from '@evidgate/ui/icon';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { HlmTabsImports } from '@evidgate/ui/tabs';

import { AiSettingsDataService } from '../../../core/data/ai-settings-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { DesktopRequiredNoticeComponent } from '../../../shared/ui/narrow/desktop-required-notice.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { HeaderActionsDirective, PageHeaderComponent } from '../../../shared/ui/page-header';
import { LiveStatusComponent } from '../../../shared/ui/states/live-status.component';
import { GenerationAttachmentStore } from './generation-attachment.store';
import { GenerationCasesStageComponent } from './generation-cases-stage.component';
import { GenerationEstimateStageComponent } from './generation-estimate-stage.component';
import { GenerationFlowStore } from './generation-flow.store';
import { GenerationInputStageComponent } from './generation-input-stage.component';
import { LeaveQuestion } from './generation-leave';
import { GenerationLeaveDialogComponent } from './generation-leave-dialog.component';
import { blockingText, type GenerationLocale, RUN_TEXT } from './generation-messages';
import { GenerationProgressStageComponent } from './generation-progress-stage.component';
import { GenerationReviewStageComponent } from './generation-review-stage.component';
import { GenerationReviewStore } from './generation-review.store';
import { GenerationRunStore } from './generation-run.store';
import { GenerationSummaryComponent } from './generation-summary.component';
import {
  GENERATION_STAGE_LABELS,
  GENERATION_STAGES,
  type GenerationStage,
  isGenerationStage,
} from './generation-stages';

@Component({
  selector: 'app-generation-page',
  imports: [
    NgTemplateOutlet,
    RouterLink,
    HlmAlert,
    HlmAlertDescription,
    HlmAlertTitle,
    HlmButton,
    HlmIcon,
    HlmLabel,
    HlmSelectImports,
    HlmTabsImports,
    ShellIconComponent,
    DesktopRequiredNoticeComponent,
    HeaderActionsDirective,
    PageHeaderComponent,
    LiveStatusComponent,
    GenerationCasesStageComponent,
    GenerationEstimateStageComponent,
    GenerationInputStageComponent,
    GenerationLeaveDialogComponent,
    GenerationProgressStageComponent,
    GenerationReviewStageComponent,
    GenerationSummaryComponent,
  ],
  providers: [
    GenerationFlowStore,
    GenerationAttachmentStore,
    GenerationRunStore,
    GenerationReviewStore,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './generation.page.html',
  host: { class: 'grid min-w-0 gap-(--eg-space-5) text-foreground' },
})
export class GenerationPage {
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  private readonly router = inject(Router);
  private readonly session = inject(SessionStore);
  private readonly settings = inject(AiSettingsDataService);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly policy = inject(NarrowMutationPolicy);
  protected readonly flow = inject(GenerationFlowStore);
  protected readonly run = inject(GenerationRunStore);
  private readonly review = inject(GenerationReviewStore);
  private readonly attachment = inject(GenerationAttachmentStore);
  private readonly locale: GenerationLocale = inject(LOCALE_ID).startsWith('vi') ? 'vi' : 'en';
  protected readonly leave = new LeaveQuestion();
  private readonly header = viewChild.required(PageHeaderComponent);

  private readonly scope = toSignal(
    combineLatest([
      combineLatest(this.route.pathFromRoot.map((route) => route.paramMap)),
      this.route.queryParamMap,
    ]).pipe(
      map(([params, query]) => ({
        orgId: params.map((param) => param.get('orgId')).find(Boolean) ?? '',
        projectId: params.map((param) => param.get('projectId')).find(Boolean) ?? '',
        runId: query.get('run'),
        nodeId: query.get('node'),
        requirementId: query.get('requirement'),
      })),
    ),
    { requireSync: true },
  );
  protected readonly orgId = computed(() => this.scope().orgId);
  protected readonly projectId = computed(() => this.scope().projectId);
  private readonly runId = computed(() => this.scope().runId);
  private readonly nodeId = computed(() => this.scope().nodeId);
  private readonly requirementId = computed(() => this.scope().requirementId);

  protected readonly title = $localize`:@@authoring.generation.title:Generate tests`;
  protected readonly description = $localize`:@@authoring.generation.description:Turn a requirement into a reviewed checklist, then into test case drafts.`;
  protected readonly stages = GENERATION_STAGES;
  protected readonly stageLabels = GENERATION_STAGE_LABELS;
  protected readonly stage = signal<GenerationStage>(this.scope().runId ? 'progress' : 'input');
  protected readonly stageLabel = (stage: string): string =>
    isGenerationStage(stage) ? GENERATION_STAGE_LABELS[stage] : stage;

  protected readonly projectName = computed(
    () => this.session.currentProject()?.name ?? this.projectId(),
  );
  protected readonly projectKey = computed(() => {
    const project = this.session.currentProject();
    return project?.slug ? `${project.slug} / ${project.case_prefix}` : null;
  });
  private readonly projectRoute = computed(() => [
    '/orgs',
    this.orgId(),
    'projects',
    this.projectId(),
  ]);
  protected readonly manualRoute = computed(() => [...this.projectRoute(), 'authoring']);
  protected readonly settingsRoute = computed(() => [...this.projectRoute(), 'ai-settings']);
  protected readonly profilesRoute = computed(() => [...this.settingsRoute(), 'role-profiles']);
  protected readonly usageRoute = computed(() =>
    this.session.has('usage:read') ? ['/orgs', this.orgId(), 'usage'] : null,
  );
  private readonly settingsHead = resource({
    params: () => (this.session.has('authoring:read') ? this.projectId() : undefined),
    loader: ({ params, abortSignal }) => this.settings.read(params, abortSignal),
  });
  protected readonly settingsVersion = computed(() =>
    this.settingsHead.hasValue() ? this.settingsHead.value().view.version_no : null,
  );

  /** One polite line that changes only when the step itself changes. */
  protected readonly announcement = computed(() => {
    if (this.flow.preparing()) {
      return $localize`:@@authoring.generation.announce-estimating:Estimating the AI credit cost.`;
    }
    if (this.stage() === 'estimate') {
      const blocking = this.flow.blocking();
      if (blocking !== null) return blockingText(blocking.kind, this.locale);
      return this.flow.estimateForInput() === null
        ? ''
        : $localize`:@@authoring.generation.announce-estimate:The credit estimate is ready.`;
    }
    if (this.stage() === 'input') {
      const attachment = this.attachment.announcement();
      if (attachment !== '') return attachment;
    }
    if (this.run.stillRunning()) return RUN_TEXT.stillRunning[this.locale];
    return this.run.announcement();
  });

  private openedResult: string | null = null;

  constructor() {
    this.bindStores();
    this.followRun();
    this.retireAttachmentNews();
    this.warnBeforeUnload();
    // Narrowing removes the controls that may hold focus; keep it on the page title.
    let wasDesktop = this.policy.canMutate();
    afterRenderEffect(() => {
      const desktop = this.policy.canMutate();
      if (wasDesktop && !desktop && this.focusIsLost()) this.header().focusTitle();
      wasDesktop = desktop;
    });
  }

  private bindStores(): void {
    effect(() => {
      const projectId = this.projectId();
      const canGenerate = this.session.has('authoring:generate');
      const canWrite = this.session.has('authoring:write');
      const narrow = !this.policy.canMutate();
      untracked(() => {
        const locale = this.locale;
        this.flow.configure({ projectId, locale, canGenerate, narrow });
        this.attachment.configure(projectId);
        this.run.configure({ locale, canGenerate, narrow });
        this.review.configure({ canWrite, narrow });
      });
    });
    effect(() => {
      const projectId = this.projectId();
      const runId = this.runId();
      untracked(() => {
        // Drafts of a run that left the URL must not stay visible or acceptable.
        this.review.reset();
        if (runId === null) this.run.stop();
        else this.run.watch(projectId, runId);
      });
    });
    effect(() => {
      this.projectId();
      const node = this.nodeId();
      if (node !== null) untracked(() => this.flow.setFeatureNode(node));
    });
    effect(() => {
      const detail = this.run.detail();
      const projectId = this.run.projectId();
      const runId = this.run.runId();
      const etag = this.run.etag();
      if (detail === null || projectId === null || runId === null) return;
      untracked(() => this.review.setRun(projectId, runId, detail, etag));
    });
    // A link from a requirement page arrives with that requirement chosen.
    const canReadRequirements = computed(() => this.session.has('authoring:read'));
    effect(() => {
      this.projectId();
      const requirement = this.requirementId();
      if (requirement === null || !canReadRequirements()) return;
      untracked(() => void this.flow.linkRequirement(requirement));
    });
  }

  /** The next edit or step ends the news that a file was cancelled or removed. */
  private retireAttachmentNews(): void {
    effect(() => {
      this.stage();
      this.flow.requirement();
      this.flow.featureNodeId();
      this.flow.outputKind();
      untracked(() => this.attachment.forgetDropped());
    });
  }

  private followRun(): void {
    let project = this.projectId();
    effect(() => {
      const next = this.projectId();
      if (next === project) return;
      project = next;
      untracked(() => this.stage.set(this.runId() ? 'progress' : 'input'));
    });
    // A finished run opens its result once; the user can still return to the progress step.
    effect(() => {
      const detail = this.run.detail();
      if (detail === null || detail.state !== 'succeeded') return;
      // A cancel in flight, or answered "already finished", stays on the progress step: that is
      // where its answer is written.
      if (this.run.canceling() || this.run.cancelUnchanged()) return;
      if (this.openedResult === detail.generation_id) return;
      untracked(() => {
        if (this.stage() !== 'progress') return;
        this.openedResult = detail.generation_id;
        this.open(detail.action === 'test_case' ? 'cases' : 'review', 'if-lost');
      });
    });
  }

  /** True unless a file is still being sent and the user chooses to stay. */
  confirmLeave(): boolean | Promise<boolean> {
    return this.attachment.transferring() ? this.leave.ask() : true;
  }

  private warnBeforeUnload(): void {
    const view = inject(DOCUMENT).defaultView;
    const warn = (event: BeforeUnloadEvent): void => {
      if (!this.attachment.transferring()) return;
      event.preventDefault();
      event.returnValue = '';
    };
    view?.addEventListener('beforeunload', warn);
    this.destroyRef.onDestroy(() => view?.removeEventListener('beforeunload', warn));
  }

  protected select(value: unknown): void {
    if (typeof value === 'string' && isGenerationStage(value)) this.stage.set(value);
  }

  protected open(stage: GenerationStage, focus: 'always' | 'if-lost' = 'always'): void {
    this.stage.set(stage);
    this.focusHeading(focus);
  }

  protected async estimate(): Promise<void> {
    if (!this.policy.allowsMutation()) return;
    this.open('estimate');
    await this.flow.prepare();
    if (this.stage() === 'estimate') this.focusHeading('if-lost');
  }

  protected async submit(): Promise<void> {
    if (!this.policy.allowsMutation()) return;
    if (!this.flow.canCreate() && !this.flow.confirm()) return;
    const receipt = await this.flow.submit();
    if (receipt === null) {
      // A requirement moved to a newer version: show the cost of that one before a new press.
      const moved = this.flow.moved();
      if (moved.length > 0 && moved.every((row) => row.to !== null)) await this.estimate();
      return;
    }
    await this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { run: receipt.generation_id },
      queryParamsHandling: 'merge',
    });
    this.open('progress');
  }

  /** A retry is a new preflight; without the typed input the user starts from its own step. */
  protected retry(): void {
    const typed =
      this.flow.requirement().trim() !== '' ||
      this.flow.document() !== null ||
      this.flow.requirements().length > 0;
    if (typed || this.flow.selectedItemIds().length > 0) {
      void this.estimate();
      return;
    }
    this.open(this.run.detail()?.action === 'test_case' ? 'cases' : 'input');
  }

  private focusHeading(focus: 'always' | 'if-lost'): void {
    // The user may have left while the request that leads here was still running.
    if (this.destroyRef.destroyed) return;
    afterNextRender(
      () => {
        if (focus === 'if-lost' && !this.focusIsLost()) return;
        this.host.nativeElement.querySelector<HTMLElement>('[data-stage-heading]')?.focus();
      },
      { injector: this.injector },
    );
  }

  private focusIsLost(): boolean {
    const active = this.host.nativeElement.ownerDocument.activeElement;
    return active === null || active === this.host.nativeElement.ownerDocument.body;
  }
}
