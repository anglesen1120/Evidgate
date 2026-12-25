// Wizard step 3: shows the first run that was not canceled, as the server reports it. It does not
// start a run and never moves the wizard on; the shell's own Next does that once it has finished.

import { DOCUMENT, formatDate } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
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
import { HlmDialogService } from '@evidgate/ui/dialog';

import type { AttemptRow } from '../../../shared/run/attempt-summary';
import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import { shortDateFormat } from '../../../shared/time/short-date-format';
import { RunStatePillComponent } from '../../../shared/ui/chips/run-state-pill.component';
import { AttemptInspectorHandle } from '../../../shared/ui/run/attempts/attempt-inspector.dialog';
import { AttemptsTableComponent } from '../../../shared/ui/run/attempts/attempts-table.component';
import { DecisionViewComponent } from '../../../shared/ui/run/decision/decision-view.component';
import { RunTimelineComponent } from '../../../shared/ui/run/timeline/run-timeline.component';
import {
  ErrorPatternComponent,
  ForbiddenPatternComponent,
  LoadingPatternComponent,
  NotFoundPatternComponent,
  patternForError,
} from '../../../shared/ui/states';
import { CopyValueButtonComponent } from '../../../shared/ui/values/copy-value-button.component';
import { CommandSnippetComponent } from '../command-snippet.component';
import { buildSampleRunCommands } from './sample-run-commands';
import {
  checkedLabel,
  frozenRevisionLabel,
  retryWaitLabel,
  SAMPLE_COPY,
  SAMPLE_PENDING_MESSAGES,
  SAMPLE_STAGE_MESSAGES,
  SAMPLE_STAGE_TITLES,
  type SampleStage,
} from './sample-run.copy';
import { SampleRunStore } from './sample-run.store';

@Component({
  selector: 'app-onboarding-sample-run',
  imports: [
    RouterLink,
    HlmAlertImports,
    HlmButton,
    HlmCard,
    HlmCardTitle,
    RunStatePillComponent,
    RunTimelineComponent,
    DecisionViewComponent,
    AttemptsTableComponent,
    ErrorPatternComponent,
    ForbiddenPatternComponent,
    LoadingPatternComponent,
    NotFoundPatternComponent,
    CopyValueButtonComponent,
    CommandSnippetComponent,
  ],
  providers: [SampleRunStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './sample-run.component.html',
  host: { class: 'block min-w-0' },
})
export class OnboardingSampleRunComponent {
  protected readonly store = inject(SampleRunStore);

  private readonly document = inject(DOCUMENT);
  private readonly dialog = inject(HlmDialogService);
  private readonly locale = inject(LOCALE_ID);
  private readonly entryActive = inject(ENTRY_ACTIVE);
  private readonly dateTimeFormat = shortDateFormat(this.locale, true);

  readonly orgId = input.required<string>();
  readonly projectId = input.required<string>();
  /** The run each time it changes, `null` once canceled, so the wizard's marks follow it. */
  readonly runObserved = output<RunStateDto | null>();

  protected readonly copy = SAMPLE_COPY;
  protected readonly subsectionSize = 'subsection' as const;
  /** Names the suite page only in a build that serves it. */
  protected readonly needsRevisions = this.entryActive('suites')
    ? `${SAMPLE_COPY.needsRevisions} ${SAMPLE_COPY.needsRevisionsSuite}`
    : SAMPLE_COPY.needsRevisions;
  private readonly runsOpen = this.entryActive('runs');
  protected readonly stage = computed<SampleStage>(() => {
    const state = this.store.run()?.state;
    return state === undefined || state === 'canceled' ? 'waiting' : state;
  });
  protected readonly title = computed(() => SAMPLE_STAGE_TITLES[this.stage()]);
  protected readonly commands = computed(() => buildSampleRunCommands(this.projectId()));
  protected readonly decisionPending = computed(
    () => this.store.terminal() && this.store.decision()?.kind === 'pending',
  );
  protected readonly message = computed(() => {
    const pending = this.decisionPending() ? SAMPLE_PENDING_MESSAGES[this.stage()] : undefined;
    return pending ?? SAMPLE_STAGE_MESSAGES[this.stage()];
  });
  protected readonly checking = computed(() => this.store.check() === 'busy');
  protected readonly checkNote = computed(() => {
    if (this.store.stopped()) return this.copy.stopped;
    return this.store.check() === 'done' ? this.copy.checkedNoDecision : this.copy.noDecisionYet;
  });
  protected readonly frozenRevision = computed(() => {
    const revision = this.store.revision();
    if (revision === null) return null;
    const frozenAt = formatDate(revision.created_at, this.dateTimeFormat, this.locale, 'UTC');
    return frozenRevisionLabel(revision, frozenAt);
  });
  /** The served wait of a check refused as rate limited; `null` for every other failure. */
  protected readonly rateLimitWait = computed(() => {
    const error = this.store.pollError();
    if (error?.kind !== 'rate_limited') return null;
    const seconds = error.retryAfterSeconds;
    return seconds === null ? this.copy.retryWaitUnknown : retryWaitLabel(seconds);
  });
  /** Why Check now is held, unless the rate-limit alert above already says the same. */
  protected readonly waitNote = computed(() => {
    const seconds = this.store.retryAfterSeconds();
    if (!this.store.waiting() || seconds === null) return null;
    const note = retryWaitLabel(seconds);
    return note === this.rateLimitWait() ? null : note;
  });
  /** Changes on a state change, a failed or requested check or the end of checking only. */
  protected readonly announcement = computed(() => {
    if (this.store.phase() !== 'ready') return '';
    if (this.checking()) return this.copy.checkingNow;
    if (this.store.pollError()) {
      const wait = this.rateLimitWait();
      return wait === null
        ? this.copy.pollFailed
        : `${this.copy.pollFailed} ${this.copy.rateLimited}. ${wait}`;
    }
    const title = this.store.canceled()
      ? `${this.copy.canceledTitle}. ${this.title()}`
      : this.title();
    const status = this.store.stopped() ? `${title}. ${this.copy.stopped}` : title;
    if (this.store.check() !== 'done') return status;
    return this.decisionPending() ? this.copy.checkedNoDecision : checkedLabel(status);
  });
  protected readonly loadPattern = computed(() => {
    const error = this.store.loadError();
    return error === null ? null : patternForError(error);
  });
  /** `null`, like `runsLink`, while the build serves no run screens. */
  protected readonly runLink = computed(() => {
    const run = this.store.run();
    return run === null || !this.runsOpen
      ? null
      : ['/orgs', this.orgId(), 'projects', this.projectId(), 'runs', run.run_id];
  });
  protected readonly runsLink = computed(() =>
    this.runsOpen ? ['/orgs', this.orgId(), 'projects', this.projectId(), 'runs'] : null,
  );

  private readonly root = viewChild.required<ElementRef<HTMLElement>>('root');
  private readonly inspector = new AttemptInspectorHandle(this.dialog);
  private focused: Element | null = null;
  private observed = '';

  constructor() {
    effect(() => {
      const projectId = this.projectId();
      untracked(() => this.store.start(projectId));
    });
    effect(() => {
      const run = this.store.run();
      if (run === null && !this.store.canceled()) return;
      const key =
        run === null
          ? 'canceled'
          : `${run.run_id}|${run.state}|${run.current_evidence_revision_id}`;
      if (key === this.observed) return;
      this.observed = key;
      untracked(() => this.runObserved.emit(run));
    });
    // A new answer can remove the focused control; keep the visitor's place in the step.
    afterRenderEffect(() => {
      this.stage();
      this.store.canceled();
      this.store.phase();
      this.store.stopped();
      this.checking();
      this.decisionPending();
      const focused = this.focused;
      if (focused === null || focused.isConnected) return;
      this.focused = null;
      const active = this.document.activeElement;
      if (active === null || active === this.document.body) this.root().nativeElement.focus();
    });
    inject(DestroyRef).onDestroy(() => this.inspector.close());
  }

  protected rememberFocus(event: FocusEvent): void {
    this.focused = event.target instanceof Element ? event.target : null;
  }

  protected inspect(attempt: AttemptRow): void {
    this.inspector.open({ attempt, attempts: this.store.attempts() ?? [] });
  }
}
