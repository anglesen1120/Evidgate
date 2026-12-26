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
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmTabsImports } from '@evidgate/ui/tabs';
import { ForbiddenPatternComponent } from '../../../shared/ui/states/forbidden-pattern.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { LiveStatusComponent } from '../../../shared/ui/states/live-status.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import { ClearOfResultBarDirective } from './manual-run-bar-clearance.directive';
import { ManualRunBindDialogComponent } from './manual-run-bind-dialog.component';
import { ManualRunCaseListComponent } from './manual-run-case-list.component';
import { ManualRunCaseViewComponent } from './manual-run-case-view.component';
import {
  ManualRunCloseDialogComponent,
  type CloseDialogResult,
} from './manual-run-close-dialog.component';
import { ManualRunCloseStore } from './manual-run-close.store';
import { ManualRunFileTrayComponent } from './manual-run-file-tray.component';
import { ManualRunFilesStore } from './manual-run-files.store';
import { ManualRunHeaderComponent } from './manual-run-header.component';
import { ManualRunLatestResultComponent } from './manual-run-latest-result.component';
import type { UnsentWorkPage } from './manual-run-leave';
import { CreatedNotice, endsArrival } from './manual-run-created-notice';
import { announcementText, blockText } from './manual-run-page.text';
import { ManualRunReceiptComponent } from './manual-run-receipt.component';
import { ManualRunRecordPanelComponent } from './manual-run-record-panel.component';
import { ManualRunResultBarComponent } from './manual-run-result-bar.component';
import { ManualRunShortcutHelpComponent } from './manual-run-shortcut-help.component';
import {
  hasOpenOverlay,
  ManualRunShortcutPreference,
  shortcutFor,
  type Command,
} from './manual-run-shortcuts';
import { ManualRunSummaryComponent } from './manual-run-summary.component';
import { ManualRunSummaryStore } from './manual-run-summary.store';
import { ManualRunUnsentComponent } from './manual-run-unsent.component';
import { MANUAL_RUN_COPY } from './manual-runs.copy';
import {
  noteTooLong,
  RUN_ANNOUNCE_COPY,
  RUN_CASE_COPY,
  RUN_PAGE_COPY,
  RUN_RESULT_COPY,
} from './manual-run.copy';
import {
  codePointLength,
  isArtifactUnavailable,
  NOTE_MAX,
  type Intent,
  type ResultStatus,
} from './manual-run.model';
import { ManualRunPeople } from './manual-run-people.store';
import { ManualRunStore } from './manual-run.store';
import { ManualRunsRoute } from './manual-runs-route';
import { FilingAvailabilityStore } from '../../../shared/tracker-filing/filing-availability.store';
import { ManualResultFilingComponent } from '../../../shared/tracker-filing/manual-result-filing.component';

/** Where the last press stood, so focus can follow it when the answer changes what is shown. */
interface Watched {
  readonly runCaseId: string;
  readonly state: Intent['state'] | null;
  readonly status: ResultStatus | null;
  /** The press was unconfirmed at some point: its resolution returns focus to the button. */
  readonly unconfirmed: boolean;
}

/** One run being executed: the case rail and the pinned case, the summary tab and the close. */
@Component({
  selector: 'app-manual-run-page',
  imports: [
    ClearOfResultBarDirective,
    HlmButton,
    HlmTabsImports,
    ForbiddenPatternComponent,
    InlineFeedbackComponent,
    LiveStatusComponent,
    RequestStateComponent,
    PageHeaderComponent,
    ManualRunBindDialogComponent,
    ManualRunCaseListComponent,
    ManualRunCaseViewComponent,
    ManualRunCloseDialogComponent,
    ManualRunFileTrayComponent,
    ManualRunHeaderComponent,
    ManualResultFilingComponent,
    ManualRunLatestResultComponent,
    ManualRunReceiptComponent,
    ManualRunRecordPanelComponent,
    ManualRunResultBarComponent,
    ManualRunShortcutHelpComponent,
    ManualRunSummaryComponent,
    ManualRunUnsentComponent,
  ],
  providers: [
    FilingAvailabilityStore,
    ManualRunsRoute,
    ManualRunPeople,
    ManualRunFilesStore,
    ManualRunStore,
    ManualRunCloseStore,
    ManualRunSummaryStore,
  ],
  templateUrl: './manual-run.page.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'grid min-w-0 content-start gap-(--eg-space-5)',
    '(document:keydown)': 'onKeydown($event)',
    '(window:beforeunload)': 'warnBeforeUnload($event)',
  },
})
export class ManualRunPage implements UnsentWorkPage {
  private readonly router = inject(Router);
  private readonly activatedRoute = inject(ActivatedRoute);
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly filing = inject(FilingAvailabilityStore);
  protected readonly route = inject(ManualRunsRoute);
  protected readonly store = inject(ManualRunStore);
  protected readonly files = inject(ManualRunFilesStore);
  protected readonly summary = inject(ManualRunSummaryStore);
  protected readonly preference = inject(ManualRunShortcutPreference);

  protected readonly copy = RUN_PAGE_COPY;
  protected readonly words = MANUAL_RUN_COPY;
  protected readonly caseCopy = RUN_CASE_COPY;

  protected readonly spoken = signal('');
  protected readonly dialog = signal<'close' | 'bind' | null>(null);
  protected readonly created = new CreatedNotice(this.document.defaultView?.history);
  protected readonly caseOpen = computed(() => this.route.case() !== null);
  protected readonly positionMissing = computed(() => {
    const requested = this.route.case();
    return requested !== null && this.store.total() > 0 && requested > this.store.total();
  });
  protected readonly draftIds = computed<Readonly<Record<string, true>>>(() =>
    Object.fromEntries([...this.store.drafts().keys()].map((id) => [id, true] as const)),
  );
  protected readonly draftCount = computed(() => this.store.drafts().size);
  protected readonly frozen = computed(() => {
    const state = this.store.activeDraft()?.intent?.state;
    return state === 'sending' || state === 'unknown';
  });
  protected readonly noteError = computed(() =>
    codePointLength(this.store.activeDraft()?.note ?? '') > NOTE_MAX ? noteTooLong(NOTE_MAX) : null,
  );
  protected readonly blockedReason = computed(() => {
    const block = this.store.recordBlocked();
    return block ? blockText(block) : null;
  });
  protected readonly closeBlockedText = computed(() => {
    const block = this.store.closeBlocked();
    if (!block) return null;
    return block.kind === 'sending' ? RUN_RESULT_COPY.stillSaving : RUN_RESULT_COPY.confirmFirst;
  });
  protected readonly conflictText = computed(() => {
    const unsent = this.store.unsent();
    if (unsent.length === 0) return this.copy.conflictNothing;
    return unsent.some((item) => item.status !== null)
      ? this.copy.conflictClosed
      : this.copy.conflictDrafts;
  });
  protected readonly reportCommands = computed(() =>
    this.route.canReport() ? this.route.commands('reports', 'new') : null,
  );
  protected readonly authoringBase = computed(() => this.route.commands());

  private readonly header = viewChild(ManualRunHeaderComponent);
  private readonly caseList = viewChild(ManualRunCaseListComponent);
  private readonly caseView = viewChild(ManualRunCaseViewComponent);
  private readonly panel = viewChild(ManualRunRecordPanelComponent);
  private readonly tray = viewChild(ManualRunFileTrayComponent);
  private readonly bar = viewChild(ManualRunResultBarComponent);
  private readonly receipt = viewChild(ManualRunReceiptComponent);
  private readonly createdBanner = viewChild<ElementRef<HTMLElement>>('createdBanner');
  private readonly closedBanner = viewChild<ElementRef<HTMLElement>>('closedBanner');
  private readonly lostBanner = viewChild<ElementRef<HTMLElement>>('lostBanner');
  private watched: Watched | null = null;

  constructor() {
    effect(() => {
      const runId = this.route.manualRunId();
      // The scope is absent without `authoring:read`, and changes when the project does.
      const projectId = this.route.scope()?.projectId;
      if (runId === null || !projectId) return;
      untracked(() => void this.store.open(runId, projectId, this.route.case()));
    });
    this.followUrl();
    this.followSummary();
    this.followAnnouncements();
    this.followIntent();
    this.followBanners();
  }

  hasUnsentWork(): boolean {
    return this.store.dirty();
  }

  protected warnBeforeUnload(event: BeforeUnloadEvent): void {
    if (!this.hasUnsentWork()) return;
    event.preventDefault();
    event.returnValue = '';
  }

  protected reload(): void {
    const runId = this.route.manualRunId();
    const projectId = this.route.scope()?.projectId;
    if (runId !== null && projectId) void this.store.open(runId, projectId, this.route.case());
  }

  protected openRow(position: number): void {
    this.store.select(position);
    // The first opening pushes history, so Back returns to the list on a phone.
    void this.setQuery({ case: position }, this.caseOpen());
    this.after(() => this.caseView()?.focusHeading());
  }

  protected backToList(): void {
    const position = this.store.activePosition();
    void this.setQuery({ case: null }, true);
    this.after(() => this.caseList()?.focusRow(position));
  }

  protected focusCase(): void {
    this.caseView()?.focusHeading();
  }

  /** `fromKey` moves focus to the case heading; a pressed button keeps its own. */
  protected step(direction: 'previous' | 'next', fromKey: boolean): void {
    const before = this.store.activePosition();
    if (direction === 'next') this.store.next();
    else this.store.previous();
    this.moved(before, fromKey);
  }

  protected stepOpen(fromKey: boolean): void {
    const before = this.store.activePosition();
    this.store.nextWithoutResult();
    if (this.store.activePosition() === before) {
      if (this.store.allLoaded()) this.spoken.set(RUN_ANNOUNCE_COPY.noOpenCase);
      return;
    }
    this.moved(before, fromKey);
  }

  protected record(status: ResultStatus): void {
    const block = this.store.recordBlocked();
    if (block) {
      this.spoken.set(blockText(block));
      return;
    }
    this.store.record(status);
  }

  protected setView(view: string): void {
    void this.setQuery({ view: view === 'summary' ? 'summary' : null }, true);
  }

  protected closeEnded(result: CloseDialogResult): void {
    this.dialog.set(null);
    if (result.kind === 'closed') {
      this.store.onClosed(result.receipt);
      this.after(() => this.receipt()?.focusHeading());
    } else if (result.kind === 'already-closed') {
      void this.store.refreshCase();
    } else {
      this.returnFocus(() => this.header()?.focusCloseButton());
    }
  }

  /** Focus that stood on the line goes to the page title. */
  protected dropCreated(): void {
    if (!this.created.shown()) return;
    const held = this.createdBanner()?.nativeElement.contains(this.document.activeElement);
    this.created.drop();
    if (held) this.after(() => this.host.nativeElement.querySelector('h1')?.focus());
  }

  protected bindEnded(): void {
    this.dialog.set(null);
    this.returnFocus(() => this.header()?.focusReleaseButton());
  }

  /** A dialog's button is gone when the run stopped taking writes under it: its notice then. */
  private returnFocus(toButton: () => void): void {
    this.after(() => {
      const notice = this.lostBanner() ?? this.closedBanner();
      if (this.store.canWrite()) toButton();
      else if (notice) notice.nativeElement.focus();
      else this.receipt()?.focusHeading();
    });
  }

  protected onKeydown(event: KeyboardEvent): void {
    if (event.defaultPrevented || this.store.status() !== 'ready') return;
    const command = shortcutFor(event, {
      enabled: this.preference.enabled(),
      canRecord: this.store.canWrite() && this.store.activeCase() !== null,
      summary: this.route.view() === 'summary',
      narrowList: !this.caseOpen() && this.narrow(),
      overlay: hasOpenOverlay(this.document),
    });
    if (!command) return;
    event.preventDefault();
    this.run(command);
  }

  private run(command: Command): void {
    switch (command.kind) {
      case 'record':
        this.record(command.status);
        return;
      case 'next':
      case 'previous':
        this.step(command.kind, true);
        return;
      case 'next-without-result':
        this.stepOpen(true);
        return;
      case 'note':
      case 'attach': {
        const block = this.store.recordBlocked();
        if (block?.kind === 'sending' || block?.kind === 'unconfirmed') {
          this.spoken.set(blockText(block));
        } else if (command.kind === 'note') {
          this.panel()?.focusNote();
        } else {
          this.tray()?.open();
        }
        return;
      }
    }
  }

  private moved(before: number, fromKey: boolean): void {
    const position = this.store.activePosition();
    if (position === before) return;
    void this.setQuery({ case: position }, true);
    if (fromKey) this.after(() => this.caseView()?.focusHeading());
  }

  private setQuery(
    queryParams: Readonly<Record<string, string | number | null>>,
    replaceUrl: boolean,
  ): Promise<boolean> {
    return this.router.navigate([], {
      relativeTo: this.activatedRoute,
      queryParams,
      queryParamsHandling: 'merge',
      replaceUrl,
    });
  }

  private narrow(): boolean {
    return this.document.defaultView?.matchMedia?.('(max-width: 767.98px)').matches === true;
  }

  private after(focus: () => void): void {
    afterNextRender(focus, { injector: this.injector });
  }

  /** Back and forward, or a pasted `case=`, move the store to the URL's position. */
  private followUrl(): void {
    effect(() => {
      const position = this.route.case();
      const ready = this.store.status() === 'ready';
      untracked(() => {
        if (!ready || position === null || position > this.store.total()) return;
        if (position !== this.store.activePosition()) this.store.select(position);
        this.files.clearDownloadProblem();
      });
    });
  }

  /** Reads the summary when its tab opens, and again when the run closes under it. */
  private followSummary(): void {
    const runState = computed(() => this.store.header()?.state ?? null);
    effect(() => {
      const runId = this.route.manualRunId();
      const open = this.route.view() === 'summary' && runState() !== null;
      untracked(() => {
        if (!open || runId === null) return;
        const held = this.summary.runId() === runId && this.summary.summary() !== null;
        if (held) void this.summary.refresh();
        else void this.summary.load(runId);
      });
    });
  }

  private followAnnouncements(): void {
    effect(() => {
      const announcement = this.store.announcement();
      if (!announcement) return;
      untracked(() => {
        this.spoken.set(announcementText(announcement, Object.values(this.files.byCase()).flat()));
        if (endsArrival(announcement)) this.dropCreated();
      });
    });
  }

  /** Unconfirmed: the retry; resolved: the pressed button; refused for a file: the tray. */
  private followIntent(): void {
    effect(() => {
      const view = this.store.activeCase();
      const intent = this.store.activeDraft()?.intent ?? null;
      untracked(() => this.moveWithIntent(view?.runCaseId ?? null, intent));
    });
  }

  private moveWithIntent(runCaseId: string | null, intent: Intent | null): void {
    const last = this.watched?.runCaseId === runCaseId ? this.watched : null;
    if (runCaseId === null) return;
    const state = intent?.state ?? null;
    const unconfirmed = state === 'unknown' || (last?.unconfirmed === true && state === 'sending');
    this.watched = {
      runCaseId,
      state,
      status: intent?.status ?? last?.status ?? null,
      unconfirmed,
    };
    if (!last || last.state === state) return;
    if (state === 'unknown') {
      this.after(() => this.panel()?.focusRetry());
    } else if (state === null && last.unconfirmed && last.status) {
      const status = last.status;
      this.after(() => this.bar()?.focusResult(status));
    } else if (state === 'refused' && isArtifactUnavailable(intent?.error)) {
      this.after(() => this.tray()?.focusHeading());
    }
  }

  private followBanners(): void {
    this.focusWhen(
      () => this.created.shown() && this.store.status() === 'ready',
      () => this.createdBanner()?.nativeElement.focus(),
    );
    // Arriving lands on the page title; the case heading is for a case the tester picks.
    this.focusWhen(
      () =>
        this.store.status() === 'ready' &&
        !this.created.arrived &&
        !this.store.closedByOther() &&
        this.store.readOnlyReason() !== 'lost',
      () => this.host.nativeElement.querySelector('h1')?.focus(),
    );
    this.focusWhen(
      () => this.store.closedByOther(),
      () => this.closedBanner()?.nativeElement.focus(),
    );
    this.focusWhen(
      () => this.store.readOnlyReason() === 'lost',
      () => this.lostBanner()?.nativeElement.focus(),
    );
  }

  /** Focuses once each time the condition turns true. */
  private focusWhen(condition: () => boolean, focus: () => void): void {
    let was = false;
    effect(() => {
      const is = condition();
      if (is && !was) untracked(() => this.after(focus));
      was = is;
    });
  }
}
