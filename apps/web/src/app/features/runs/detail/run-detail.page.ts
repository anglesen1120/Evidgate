import { DOCUMENT, formatNumber } from '@angular/common';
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
  linkedSignal,
  LOCALE_ID,
  signal,
  type Signal,
  viewChild,
  type WritableSignal,
} from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogService } from '@evidgate/ui/dialog';
import { HlmIcon } from '@evidgate/ui/icon';
import { HlmTabsImports } from '@evidgate/ui/tabs';
import { combineLatest } from 'rxjs';
import type { ApiError } from '../../../core/http/api-error';
import { PageHeaderImports } from '../../../shared/ui/page-header';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { CancelRunActionComponent } from '../actions/cancel/cancel-run-action.component';
import { AttemptsTableComponent } from '../../../shared/ui/run/attempts/attempts-table.component';
import { DecisionViewComponent } from '../../../shared/ui/run/decision/decision-view.component';
import { EvidencePanelComponent } from './evidence/evidence-panel.component';
import {
  decodeEvidenceAnchor,
  resolveEvidenceAnchor,
} from '../../../shared/run/run-evidence-anchors';
import { ManifestPanelComponent } from './manifest-panel.component';
import { producerSlotsFromRun } from './producers/producer-slots';
import {
  type ProducerPaging,
  ProducerStatusTableComponent,
} from './producers/producer-status-table.component';
import { ReleasePanelComponent } from './release/release-panel.component';
import { releaseFromDetail } from './release/release-summary';
import { parsePinnedRevision } from './revision-pin';
import { RunContextComponent } from './run-context.component';
import { NumberValueComponent } from '../../../shared/ui/values/number-value.component';
import { RunBreadcrumbItem } from '../../../shell/layout/shell-breadcrumbs.run-item';
import { AttemptInspectorHandle } from '../../../shared/ui/run/attempts/attempt-inspector.dialog';
import { ATTEMPT_ACTION } from '../../../shared/ui/run/attempts/attempt-action';
import type { AttemptRow } from '../../../shared/run/attempt-summary';
import { observeVerdictHeight, revealSelectedTab } from './run-detail-layout';
import { RunHeaderComponent } from './run-header.component';
import { RunDetailStore } from './run-detail.store';
import { RunTimelineComponent } from '../../../shared/ui/run/timeline/run-timeline.component';
import { runValueLabel } from '../../../shared/run/run-value-label';

@Component({
  selector: 'app-run-detail-page',
  imports: [
    RouterLink,
    RequestStateComponent,
    RunHeaderComponent,
    RunContextComponent,
    NumberValueComponent,
    CancelRunActionComponent,
    ManifestPanelComponent,
    ProducerStatusTableComponent,
    ReleasePanelComponent,
    RunTimelineComponent,
    EvidencePanelComponent,
    DecisionViewComponent,
    AttemptsTableComponent,
    HlmButton,
    HlmIcon,
    HlmTabsImports,
    ShellIconComponent,
    PageHeaderImports,
  ],
  providers: [RunDetailStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './run-detail.page.html',
  host: {
    '[attr.data-run-detail-status]': 'store.status()',
    '(focusin)': 'cancelPendingAttemptAnchor()',
    '(document:keydown)': 'cancelPendingAttemptAnchor()',
    '(document:pointerdown)': 'cancelPendingAttemptAnchor()',
    class:
      'block min-w-0 font-sans text-sm leading-(--eg-leading-sm) text-foreground wrap-anywhere',
  },
})
export class RunDetailPage {
  protected readonly store = inject(RunDetailStore);

  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly document = inject(DOCUMENT);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  private readonly locale = inject(LOCALE_ID);

  private readonly attemptInspector = new AttemptInspectorHandle(inject(HlmDialogService), {
    action: inject(ATTEMPT_ACTION, { optional: true }),
    runId: () => this.runId,
    refresh: () => void this.store.restartAttempts(),
  });
  private readonly destroyRef = inject(DestroyRef);
  private readonly breadcrumb = inject(RunBreadcrumbItem);
  private readonly query = toSignal(this.route.queryParamMap, { requireSync: true });
  protected readonly producerPaging = signal<ProducerPaging | null>(null);
  protected readonly countStatuses = [
    'passed',
    'failed',
    'skipped',
    'timed_out',
    'error',
    'blocked',
  ] as const;
  protected readonly statusLabel = runValueLabel;
  protected readonly detailTab = computed(() => {
    const anchor = decodeEvidenceAnchor(this.fragment() ?? '');
    if (anchor) return anchor.startsWith('attempt-') ? 'attempts' : 'evidence';
    const tab = this.query().get('tab');
    return tab === 'evidence' || tab === 'decision' || tab === 'context' ? tab : 'attempts';
  });
  private readonly verdict = viewChild('verdict', { read: ElementRef<HTMLElement> });
  private readonly tabStrip = viewChild<ElementRef<HTMLElement>>('tabStrip');

  // The header describes the current collection, not every decision this run has ever had.
  // Never place an older or differently pinned evaluation next to its completeness badge.
  protected readonly summaryDecision = computed(() => {
    if (this.store.decisionError() !== null) return null;
    const decision = this.store.decision();
    if (decision?.kind !== 'evaluated') return decision;
    const latest = this.store.latestRevisionNo();
    const pin = this.store.pinnedRevision();
    return this.store.run()?.current_evidence_revision_id &&
      decision.evidenceRevision === latest &&
      (pin === null || pin === latest)
      ? decision
      : null;
  });
  protected readonly producerSlots = computed(() => {
    const run = this.store.run();
    return run === null ? null : producerSlotsFromRun(run);
  });
  protected readonly release = computed(() => {
    const release = this.store.release();
    return release === null ? null : releaseFromDetail(release);
  });
  protected readonly releases = computed(() => {
    const seen = new Set<string>();
    return (this.store.run()?.releases ?? [])
      .filter((binding) => {
        if (seen.has(binding.release_id)) return false;
        seen.add(binding.release_id);
        return true;
      })
      .map((binding) => ({
        releaseId: binding.release_id,
        name: binding.release_name ?? null,
      }));
  });
  private runId: string | null = null;
  /** The fragment this view was opened (or navigated) with; the landing target lives there. */
  private readonly fragment = signal<string | null>(null);
  protected readonly producerTargetAnchor = computed(() =>
    decodeEvidenceAnchor(this.fragment() ?? ''),
  );
  /** The fragment landed once: a polling update never moves focus a second time. */
  private landed = false;
  private attemptAnchorCanceled = false;
  private anchorFocus: Element | null = null;
  protected readonly retryEligible = signal(false);
  /** The decision region's own retry window: a decision failure never gates the run's retry. */
  protected readonly decisionRetryEligible = signal(false);
  /** The revision list's own retry window: its failure never gates the decision or attempts. */
  protected readonly revisionsRetryEligible = signal(false);
  protected readonly releaseRetryEligible = signal(false);
  protected readonly requestStatus = computed<'loading' | 'ready' | 'error'>(() => {
    const status = this.store.status();
    return status === 'idle' || status === 'loading'
      ? 'loading'
      : status === 'ready'
        ? 'ready'
        : 'error';
  });
  protected readonly subtitle = computed(() => {
    const run = this.store.run();
    if (this.requestStatus() !== 'ready' || !run) return undefined;
    const version = formatNumber(run.version, this.locale);
    return `${runValueLabel('purpose', run.purpose)} · ${$localize`:@@runs.detail.header-version:Version ${version}:version:`}`;
  });
  protected readonly latestSnapshot = computed(() => {
    const latest = this.store.latestRevisionNo();
    return this.store.revisions()?.find((revision) => revision.revision_no === latest) ?? null;
  });
  protected readonly selectedEvidence = computed(() => {
    const pin = this.store.pinnedRevision();
    const decision = this.store.decision();
    if (decision?.kind === 'evaluated' && (pin === null || pin === decision.evidenceRevision)) {
      return decision;
    }
    return pin === null ? this.latestSnapshot() : this.store.selectedRevision();
  });
  protected readonly evidenceQualifier = computed(() => {
    const pin = this.store.pinnedRevision();
    return pin !== null && pin !== this.store.latestRevisionNo()
      ? $localize`:@@runs.evidence.selected-revision:Selected evidence revision: ${pin}:revision:`
      : null;
  });
  protected readonly attemptsStatus = computed<'loading' | 'ready' | 'error'>(() => {
    const status = this.store.attemptsStatus();
    return status === 'idle' || status === 'loading' ? 'loading' : status;
  });
  /** The revision list renders its own loading state; `idle` is the same thing before the read. */
  protected readonly revisionsStatus = computed<'loading' | 'ready' | 'error'>(() => {
    const status = this.store.revisionsStatus();
    return status === 'idle' || status === 'loading' ? 'loading' : status;
  });
  /**
   * The evidence update announced to assistive tech. The region that renders this lives outside the
   * tab panels, so a change is still spoken while the Evidence tab is hidden; the first paint sets
   * the baseline silently and an unchanged state stays silent, so polling never repeats a message.
   */
  private readonly announcedEvidence = linkedSignal<
    { readonly selected: number | null; readonly newer: number | null },
    string | null
  >({
    source: () => ({
      selected: this.store.pinnedRevision(),
      newer: this.store.newerRevisionExists() ? this.store.latestRevisionNo() : null,
    }),
    computation: (state, previous) => {
      const before = previous?.source;
      // A first paint is not an update, and a null pin is not a selection to announce.
      if (before === undefined || before.selected === null || state.selected === null) return null;
      if (before.selected === state.selected && before.newer === state.newer) return null;
      return state.newer === null
        ? $localize`:@@runs.evidence.announcement-selected:Viewing evidence revision ${state.selected}:SELECTED:`
        : $localize`:@@runs.evidence.announcement-newer:Viewing evidence revision ${state.selected}:SELECTED:. Newer revision ${state.newer}:NEWER: is available.`;
    },
  });

  protected readonly evidenceAnnouncement = computed(() => this.announcedEvidence() ?? '');

  protected readonly copy = {
    title: $localize`:@@runs.detail.title:Run detail`,
    sections: $localize`:@@runs.detail.sections:Run sections`,
    back: $localize`:@@runs.detail.back:Back to runs`,
    evidence: $localize`:@@runs.evidence.title:Evidence`,
    decision: $localize`:@@runs.decision.title:Latest live decision`,
    decisionTab: $localize`:@@runs.detail.decision-tab-compact:Live decision`,
  };
  protected readonly tabs = [
    { id: 'attempts', label: $localize`:@@runs.detail.attempts.title:Attempts` },
    { id: 'evidence', label: this.copy.evidence },
    { id: 'decision', label: this.copy.decisionTab },
    { id: 'context', label: $localize`:@@runs.detail.context-tab:Context` },
  ] as const;

  constructor() {
    this.observeRoute();
    this.observeUrlSelection();
    this.observeAnchor();
    this.watchRetryWindow(this.store.loadError, this.retryEligible);
    this.watchRetryWindow(this.store.decisionError, this.decisionRetryEligible);
    this.watchRetryWindow(this.store.revisionsError, this.revisionsRetryEligible);
    this.watchRetryWindow(this.store.releaseError, this.releaseRetryEligible);
    effect((cleanup) => {
      this.breadcrumb.id.set(
        this.requestStatus() === 'ready' ? (this.store.run()?.run_id ?? null) : null,
      );
      cleanup(() => this.breadcrumb.id.set(null));
    });
    observeVerdictHeight(this.host.nativeElement, this.verdict);
  }

  private observeRoute(): void {
    afterRenderEffect(() => revealSelectedTab(this.detailTab(), this.tabStrip()?.nativeElement));
    this.route.fragment.pipe(takeUntilDestroyed()).subscribe((fragment) => {
      if (this.fragment() === fragment) return;
      const anchor = decodeEvidenceAnchor(fragment ?? '');
      if (
        anchor?.startsWith('attempt-') &&
        this.store.run() !== null &&
        this.route.snapshot.paramMap.get('runId') === this.runId
      ) {
        void this.store.restartAttempts();
      }
      this.fragment.set(fragment);
      this.landed = false;
      this.attemptAnchorCanceled = false;
      this.anchorFocus = this.document.activeElement;
    });
    this.destroyRef.onDestroy(() => this.attemptInspector.close());
    combineLatest([this.route.paramMap, this.route.queryParamMap])
      .pipe(takeUntilDestroyed())
      .subscribe(([params, query]) => {
        const runId = params.get('runId');
        if (runId && runId !== this.runId) {
          this.attemptInspector.close();
          this.runId = runId;
          this.producerPaging.set(null);
          this.landed = false;
          this.attemptAnchorCanceled = false;
          this.anchorFocus = this.document.activeElement;
          void this.store.load(runId);
        }
        this.store.applyUrlPin(parsePinnedRevision(query.get('evidence_revision')));
      });
  }

  private observeUrlSelection(): void {
    effect(() => {
      const revision = this.store.pinnedRevision();
      const query = this.query();
      const tab = this.detailTab();
      const supplied = query.get('tab');
      const fixTab =
        (supplied !== null || decodeEvidenceAnchor(this.fragment() ?? '') !== null) &&
        supplied !== tab;
      const fixPin =
        revision !== null && parsePinnedRevision(query.get('evidence_revision')) !== revision;
      if (!fixTab && !fixPin) return;
      void this.router.navigate([], {
        relativeTo: this.route,
        queryParams: {
          ...(fixTab ? { tab } : {}),
          ...(fixPin ? { evidence_revision: revision } : {}),
        },
        queryParamsHandling: 'merge',
        replaceUrl: true,
        preserveFragment: true,
      });
    });
  }

  private observeAnchor(): void {
    effect(() => {
      const fragment = this.fragment();
      const run = this.store.run();
      const attempts = this.store.attempts();
      const loading = this.store.attemptsLoadingMore();
      const error = this.store.attemptsError();
      const anchor = decodeEvidenceAnchor(fragment ?? '');
      if (fragment === null || anchor === null || run === null || this.landed) return;
      const attempt = anchor.startsWith('attempt-');
      if (attempt && (attempts === null || loading || error !== null)) return;
      afterNextRender(
        () => {
          if (this.landed || this.fragment() !== fragment || this.store.run() !== run) return;
          if (
            attempt &&
            (this.attemptAnchorCanceled ||
              (this.document.activeElement !== this.anchorFocus &&
                this.document.activeElement !== this.host.nativeElement.closest('main') &&
                !(
                  this.document.activeElement === this.document.body &&
                  !this.anchorFocus?.isConnected
                )) ||
              this.store.attemptsLoadingMore() ||
              this.store.attemptsError() !== null)
          ) {
            return;
          }
          const target = resolveEvidenceAnchor(fragment, this.document);
          if (target !== null) {
            this.landed = true;
            this.focusEvidenceTarget(target);
          } else if (attempt) {
            void this.store.nextAttempts();
          }
        },
        { injector: this.injector },
      );
    });
  }
  protected activateTab(tab: string): Promise<boolean> {
    if (tab === this.detailTab()) return Promise.resolve(false);
    return this.router.navigate([], {
      relativeTo: this.route,
      queryParams: {
        tab,
        evidence_revision: this.store.pinnedRevision() ?? this.query().get('evidence_revision'),
      },
      queryParamsHandling: 'merge',
    });
  }

  protected inspectAttempt(attempt: AttemptRow): void {
    this.attemptInspector.open({ attempt, attempts: this.store.attempts() ?? [] });
  }

  protected cancelPendingAttemptAnchor(): void {
    if (!this.landed && decodeEvidenceAnchor(this.fragment() ?? '')?.startsWith('attempt-')) {
      this.attemptAnchorCanceled = true;
    }
  }
  /**
   * A failure opens its retry control at once, or after the answer's own `Retry-After` window. One
   * timer per failure, never a poll; a new failure replaces the previous window.
   */
  private watchRetryWindow(
    failureSource: Signal<ApiError | null>,
    eligible: WritableSignal<boolean>,
  ): void {
    effect((onCleanup) => {
      const failure = failureSource();
      const seconds = failure?.retryAfterSeconds;
      eligible.set(Boolean(failure?.retryable) && (seconds == null || seconds <= 0));
      if (failure?.retryable && seconds != null && seconds > 0) {
        const timer = setTimeout(() => eligible.set(true), seconds * 1000);
        onCleanup(() => clearTimeout(timer));
      }
    });
  }
  protected retryRelease(): void {
    const selected = this.store.selectedReleaseId();
    if (selected !== null) void this.store.loadRelease(selected);
  }
  protected retryAttempts(): void {
    void this.store.retryAttempts();
  }
  protected nextAttempts(): void {
    void this.store.nextAttempts();
  }
  protected previousAttempts(): void {
    void this.store.previousAttempts();
  }
  protected setAttemptsPageSize(size: number): void {
    void this.store.setAttemptsPageSize(size);
  }
  protected retryDecision(): void {
    if (this.decisionRetryEligible()) void this.store.refreshDecision();
  }
  protected selectRevision(revision: number): void {
    this.store.pinRevision(revision);
  }
  protected viewLatestRevision(): void {
    this.store.pinLatestRevision();
    // Pinning the newest revision removes the banner that held the action; without a handoff the
    // visitor's place would fall to `body`. The evidence heading receives it once the banner is gone.
    this.handoffEvidenceFocus('[data-evidence-newer] .evidence-newer-action');
  }
  /** The decision region's mismatch action pins the revision that decision was evaluated at. */
  protected viewDecisionEvidence(revision: number): void {
    this.store.pinRevision(revision);
    this.showEvidence();
  }
  protected showEvidence(): void {
    const focus = () => {
      const target = this.host.nativeElement.querySelector<HTMLElement>('#evidence-title');
      if (!target) return false;
      this.focusEvidenceTarget(target);
      return true;
    };
    if (this.detailTab() === 'evidence' && focus()) return;
    void this.activateTab('evidence').then(() =>
      afterNextRender(focus, { injector: this.injector }),
    );
  }
  /**
   * Moves focus to the evidence heading after the render that removed `controlSelector`, and only
   * when the control is actually gone: a control that still answers keeps the focus it had.
   */
  private handoffEvidenceFocus(controlSelector: string): void {
    afterNextRender(
      () => {
        const host: HTMLElement = this.host.nativeElement;
        if (host.querySelector(controlSelector) !== null) return;
        host.querySelector<HTMLElement>('#evidence-title')?.focus();
      },
      { injector: this.injector },
    );
  }
  /** Scrolls a landing target clear of the sticky header, then focuses it without a second scroll. */
  private focusEvidenceTarget(target: HTMLElement): void {
    target.scrollIntoView?.({ block: 'start', inline: 'nearest' });
    target.focus({ preventScroll: true });
  }
  protected loadOlderRevisions(): void {
    void this.store.loadOlderRevisions();
  }
  protected retryRevisions(): void {
    if (this.revisionsRetryEligible()) void this.store.retryRevisions();
  }
  protected reload(): void {
    if (this.runId === null || !this.retryEligible()) return;
    void this.store.load(this.runId);
    // `load` clears the pin like a route change does, but this route's query does not change on a
    // retry, so the URL's own pin is reapplied here rather than waiting for an emission.
    this.store.applyUrlPin(
      parsePinnedRevision(this.route.snapshot.queryParamMap.get('evidence_revision')),
    );
  }
}
