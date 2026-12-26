import { DOCUMENT, NgTemplateOutlet } from '@angular/common';
import { type BrnDialogRef } from '@spartan-ng/brain/dialog';
import { firstValueFrom } from 'rxjs';
import {
  afterNextRender,
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  inject,
  Injector,
  linkedSignal,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardTitle } from '@evidgate/ui/card';
import { HlmDialogService } from '@evidgate/ui/dialog';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { HlmTabsImports } from '@evidgate/ui/tabs';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { createFormFeedback } from '../../../shared/forms/form-feedback';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { FormErrorSummaryComponent } from '../../../shared/forms/form-error-summary.component';
import {
  FieldRequirementComponent,
  FormRequiredNoteComponent,
} from '../../../shared/forms/form-requirement.component';
import { ConflictDialogComponent } from '../../../shared/ui/conflict/conflict-dialog.component';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import type { BugTarget } from '../../../core/data/tracker-bugs-data.service';
import { CaseOpenBugsComponent } from '../../../shared/tracker-bugs/case-open-bugs.component';
import { DesktopRequiredNoticeComponent, NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { InlineFeedbackComponent } from '../../../shared/ui/states';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { ChecklistReviewTabComponent } from '../pending-changes/checklist-review-tab.component';
import { RequirementLeaveDialogComponent } from '../requirements/requirement-editor-leave';
import { reasonProblem, reasonRefusal } from '../authoring-reason';
import { EditorContext } from './editor-context';
import { EditorReadonlyValuesComponent } from './editor-readonly-values.component';
import { EditorRecordSummaryComponent } from './editor-record-summary.component';
import { EditorSaveBarComponent } from './editor-save-bar.component';
import { EditorStore } from './editor.store';
import { TimelineComponent } from './timeline.component';
import { VersionReasonFieldComponent } from './version-reason-field.component';
import {
  CASE_FIELDS,
  LEAD_FIELDS,
  STEP_FIELDS,
  TRAILING_FIELDS,
  PRIORITIES,
  WRITE_REASON,
  SERVER_FIELD_ERROR,
  codePoints,
  errorOf,
  priorityLabel,
  stepsText,
  textError,
  type CaseTextField,
  type StepTextField,
} from './editor.model';

interface StepFocus {
  readonly step: number;
  readonly control: 'action' | 'up' | 'down';
}

@Component({
  selector: 'app-authoring-editor',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    FormsModule,
    NgTemplateOutlet,
    RouterLink,
    HlmButton,
    HlmCard,
    HlmCardTitle,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    HlmTabsImports,
    FieldFeedbackComponent,
    FormErrorSummaryComponent,
    FormRequiredNoteComponent,
    FieldRequirementComponent,
    ConflictDialogComponent,
    PageHeaderComponent,
    DesktopRequiredNoticeComponent,
    RequestStateComponent,
    InlineFeedbackComponent,
    EditorReadonlyValuesComponent,
    EditorRecordSummaryComponent,
    EditorSaveBarComponent,
    ShellIconComponent,
    TimelineComponent,
    VersionReasonFieldComponent,
    ChecklistReviewTabComponent,
    CaseOpenBugsComponent,
  ],
  providers: [EditorStore, EditorContext],
  templateUrl: './editor.page.html',
  styleUrl: './editor.page.css',
  host: {
    class: 'block min-w-0 text-foreground',
    '(focusin)': 'rememberFocus($event)',
    '(window:beforeunload)': 'beforeUnload($event)',
  },
})
export class EditorPage {
  protected readonly store = inject(EditorStore);
  protected readonly context = inject(EditorContext);
  protected readonly viewport = inject(NarrowMutationPolicy);
  private readonly dialogs = inject(HlmDialogService);
  private readonly route = inject(ActivatedRoute);
  private readonly document = inject(DOCUMENT);
  private readonly destroy = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly pageHeadingLevel =
    typeof this.route.snapshot.data['pageHeadingLevel'] === 'number'
      ? this.route.snapshot.data['pageHeadingLevel']
      : 1;
  protected readonly leadFields = LEAD_FIELDS;
  protected readonly trailingFields = TRAILING_FIELDS;
  protected readonly stepFields = STEP_FIELDS;
  protected readonly priorities = PRIORITIES;
  protected readonly writeReason = WRITE_REASON;
  protected readonly count = codePoints;
  protected readonly errorOf = errorOf;
  protected readonly tab = linkedSignal({ source: this.store.scope, computation: () => 'editor' });
  protected readonly reviewVisited = linkedSignal({
    source: this.store.scope,
    computation: () => false,
  });
  protected readonly stepAnnouncement = signal('');
  protected readonly scopeLostTitle = $localize`:@@authoring.editor.scope-lost-title:The project of this case could not be opened again`;
  protected readonly scopeLostText = $localize`:@@authoring.editor.scope-lost-text:Nothing can be saved until it opens. Your draft is kept.`;
  protected readonly scopeRetryLabel = $localize`:@@authoring.editor.scope-retry:Try again`;
  protected readonly bugTarget = computed((): BugTarget | null => {
    const scope = this.store.scope();
    return scope ? { projectId: scope.project, kind: 'manual', caseId: scope.caseId } : null;
  });
  private readonly focusStep = signal<StepFocus | null>(null);
  protected readonly title = computed(() =>
    this.status() === 'ready'
      ? (this.store.base()?.view.title ?? $localize`:@@authoring.editor.page-title:Case editor`)
      : $localize`:@@authoring.editor.page-title:Case editor`,
  );
  protected readonly intro = computed(() => {
    const view = this.store.base()?.view;
    return this.status() === 'ready' && view
      ? `${view.code} · ${$localize`:@@authoring.editor.version-column:Version`}: ${view.version}`
      : $localize`:@@authoring.editor.intro:Edit an existing manual case. Saving appends a version; past versions remain unchanged.`;
  });
  protected readonly contentTitle = $localize`:@@authoring.editor.case-content:Case content`;
  protected readonly status = computed(() => {
    const error = errorOf(this.store.head.error());
    if (
      !this.store.scope() ||
      error?.kind === 'forbidden' ||
      error?.kind === 'not_found' ||
      error?.kind === 'unauthenticated'
    )
      return 'error';
    return this.store.base() ? 'ready' : this.store.head.error() ? 'error' : 'loading';
  });
  protected readonly blocked = computed(
    () =>
      !this.store.canWrite() ||
      !this.viewport.canMutate() ||
      this.store.locked() ||
      !this.store.retryWait.ready() ||
      !this.store.base()?.etag ||
      this.store.conflictOpen() ||
      this.store.base()?.view.state === 'retired',
  );
  /** A disabled control points at the same visible sentence that explains the whole form. */
  protected readonly lockReason = computed(() =>
    !this.store.canWrite()
      ? 'case-write-reason'
      : this.store.base()?.view.state === 'retired'
        ? 'case-retired-reason'
        : null,
  );
  protected readonly readonlyHeading = viewChild<ElementRef<HTMLElement>>('readonlyHeading');
  private readonly timeline = viewChild(TimelineComponent);
  private readonly tabStrip = viewChild<ElementRef<HTMLElement>>('tabStrip');
  private lastFocused: Element | null = null;
  private leaving: Promise<boolean> | null = null;
  private leaveRef: BrnDialogRef<boolean> | undefined;
  private readonly stepIds = computed(
    () =>
      this.store
        .draft()
        ?.steps.map((step) => step.id)
        .join(':') ?? '',
  );
  protected readonly feedback = computed(() => {
    const ids = this.stepIds().split(':').filter(Boolean);
    const caseEntry = (field: (typeof CASE_FIELDS)[number]) => ({
      id: 'case-' + field.key,
      label: field.label,
      describedBy: 'case-' + field.key + '-hint',
      error: () => this.fieldError(field.key),
    });
    // Form order, which is the order the error summary lists and focuses.
    return createFormFeedback([
      ...LEAD_FIELDS.map(caseEntry),
      {
        id: 'case-priority',
        label: $localize`:@@authoring.editor.priority:Priority`,
        error: () => this.pointerError('/priority'),
      },
      ...ids.flatMap((id, index) =>
        STEP_FIELDS.map((field) => ({
          id: 'case-step-' + index + '-' + field.key,
          label: $localize`:@@authoring.editor.step-field:Step ${index + 1}:step: · ${field.label}:field:`,
          describedBy: 'case-step-' + index + '-' + field.key + '-hint',
          error: () => this.stepError(id, field.key),
        })),
      ),
      ...TRAILING_FIELDS.map(caseEntry),
      {
        id: 'case-reason',
        label: $localize`:@@authoring.editor.version-reason:Reason for this version`,
        describedBy: 'case-reason-count',
        error: () =>
          reasonProblem(this.store.reason(), false) ?? reasonRefusal(this.store.failure()),
      },
    ]);
  });
  protected readonly conflictFields = computed(() => {
    const draft = this.store.draft();
    const server = this.store.currentConflict()?.view;
    return [
      ...CASE_FIELDS.map((field) => ({
        id: field.key,
        label: field.label,
        local: draft?.[field.key] ?? null,
        server: server?.[field.key] ?? null,
      })),
      {
        id: 'priority',
        label: $localize`:@@authoring.editor.priority:Priority`,
        local: draft ? priorityLabel(draft.priority) : null,
        server: server ? priorityLabel(server.priority) : null,
      },
      {
        id: 'steps',
        label: $localize`:@@authoring.editor.steps:Steps`,
        local: draft
          ? stepsText(draft.steps.map((step, index) => ({ ...step, no: index + 1 })))
          : null,
        server: server ? stepsText(server.steps) : null,
      },
    ];
  });
  constructor() {
    this.destroy.onDestroy(() => this.leaveRef?.close(false));
    afterRenderEffect((onCleanup) => {
      const strip = this.tabStrip()?.nativeElement;
      if (!strip) return;
      const observer = new ResizeObserver(() => this.revealActiveTab());
      observer.observe(strip);
      onCleanup(() => observer.disconnect());
    });
    afterRenderEffect(() => {
      this.tab();
      this.revealActiveTab();
    });
    afterRenderEffect(() => {
      const narrow = this.viewport.narrow();
      if (narrow && this.lastFocused && !this.document.contains(this.lastFocused))
        this.readonlyHeading()?.nativeElement.focus();
      const target = this.focusStep();
      if (!narrow && target) {
        this.focusStepControl(target);
        this.focusStep.set(null);
      }
      this.lastFocused = this.host.nativeElement.contains(this.document.activeElement)
        ? this.document.activeElement
        : null;
    });
  }
  /** A step that reaches either end disables its own move button, which would drop focus. */
  private focusStepControl({ step, control }: StepFocus): void {
    if (control === 'action') {
      this.document.getElementById('case-step-' + step + '-action')?.focus();
      return;
    }
    const button = (name: string) =>
      this.host.nativeElement.querySelector<HTMLButtonElement>(`[data-step-${name}="${step}"]`);
    const same = button(control);
    (same && !same.disabled ? same : button(control === 'up' ? 'down' : 'up'))?.focus();
  }
  private revealActiveTab(): void {
    const strip = this.tabStrip()?.nativeElement;
    if (strip) this.revealTab(strip, strip.querySelector('[aria-selected="true"]'));
  }
  protected revealTab(strip: HTMLElement, target: EventTarget | null): void {
    if (!(target instanceof HTMLElement) || strip.scrollWidth <= strip.clientWidth) return;
    const bounds = strip.getBoundingClientRect();
    const tab = target.getBoundingClientRect();
    const inset = parseFloat(getComputedStyle(strip).paddingInlineStart) || 0;
    if (tab.left < bounds.left + inset) strip.scrollLeft += tab.left - bounds.left - inset;
    else if (tab.right > bounds.right - inset) strip.scrollLeft += tab.right - bounds.right + inset;
  }
  protected rememberFocus(event: FocusEvent): void {
    this.lastFocused = event.target instanceof Element ? event.target : null;
  }
  protected fieldError(key: CaseTextField): string | null {
    const field = CASE_FIELDS.find((entry) => entry.key === key);
    const draft = this.store.draft();
    return field && draft
      ? (textError(draft[key], field.limit, field.required) ?? this.pointerError('/' + key))
      : null;
  }
  protected stepError(id: string, key: StepTextField): string | null {
    const index = this.store.draft()?.steps.findIndex((step) => step.id === id) ?? -1;
    const step = this.store.draft()?.steps[index];
    return step
      ? (textError(step[key] ?? '', 2000, key === 'action') ??
          this.pointerError('/steps/' + index + '/' + key))
      : null;
  }
  private pointerError(path: string): string | null {
    const failure = this.store.failure();
    return failure?.kind === 'validation' &&
      // A refusal naming the step list or one whole step marks every field under it.
      failure.details.some(
        ({ path: named }) =>
          named === path || (path.startsWith('/steps/') && path.startsWith(`${named}/`)),
      )
      ? SERVER_FIELD_ERROR
      : null;
  }
  protected stepFeedback(index: number, field: number) {
    // The lead fields and the priority come before the steps.
    return this.feedback().fields[LEAD_FIELDS.length + 1 + index * STEP_FIELDS.length + field];
  }
  /** The shared field template has an untyped context, so the draft is read through a typed key. */
  protected valueOf(key: CaseTextField): string {
    return this.store.draft()?.[key] ?? '';
  }
  protected entryFor(id: string) {
    return this.feedback().fields.find((entry) => entry.id === id);
  }
  protected readonly priorityLabel = priorityLabel;
  protected readonly prioritySelectLabel = $localize`:@@authoring.editor.priority:Priority`;
  protected changePriority(value: unknown): void {
    const priority = PRIORITIES.find((entry) => entry.value === value);
    if (priority) this.store.editPriority(priority.value);
  }
  protected selectTab(value: unknown): void {
    if (value === 'editor' || value === 'review' || value === 'timeline') {
      if (value === 'review') this.reviewVisited.set(true);
      this.tab.set(value);
    }
  }
  protected moveStep(id: string, offset: -1 | 1): void {
    if (this.blocked() || !this.viewport.allowsMutation()) return;
    this.store.moveStep(id, offset);
    const index = this.store.draft()?.steps.findIndex((step) => step.id === id) ?? -1;
    if (index < 0) return;
    this.focusStep.set({ step: index, control: offset < 0 ? 'up' : 'down' });
    this.stepAnnouncement.set(
      $localize`:@@authoring.editor.step-moved:Step moved to position ${index + 1}:position:.`,
    );
  }
  protected addStep(): void {
    if (this.blocked() || !this.viewport.allowsMutation()) return;
    const before = this.store.draft()?.steps.length ?? 0;
    this.store.addStep();
    if ((this.store.draft()?.steps.length ?? 0) > before)
      this.focusStep.set({ step: before, control: 'action' });
  }
  protected removeStep(id: string): void {
    if (this.blocked() || !this.viewport.allowsMutation()) return;
    const before = this.store.draft()?.steps.length ?? 0;
    const index = this.store.draft()?.steps.findIndex((step) => step.id === id) ?? -1;
    this.store.removeStep(id);
    if (before === (this.store.draft()?.steps.length ?? 0)) return;
    this.focusStep.set({ step: Math.min(index, before - 2), control: 'action' });
    this.stepAnnouncement.set(
      $localize`:@@authoring.editor.step-removed:Step removed. The remaining steps have been renumbered.`,
    );
  }
  protected async save(): Promise<void> {
    if (this.blocked() || !this.viewport.allowsMutation()) return;
    if (!this.feedback().submit()) {
      this.focusRefused();
      return;
    }
    const saved = await this.store.save();
    if (!saved && this.store.failure()?.kind === 'validation') {
      this.feedback().submit();
      this.focusRefused();
    }
  }
  /** The error summary takes focus as it opens; the first refused field takes it from there. */
  private focusRefused(): void {
    const first = this.feedback().summary()[0];
    if (!first) return;
    afterNextRender(
      { read: () => this.document.getElementById(first.id)?.focus() },
      { injector: this.injector },
    );
  }
  protected beforeUnload(event: BeforeUnloadEvent): void {
    if (this.store.dirty()) {
      event.preventDefault();
      event.returnValue = '';
    }
  }
  /** The route's deactivation question: unsaved text is never dropped without asking. */
  confirmLeave(): Promise<boolean> {
    if (!this.store.dirty()) return Promise.resolve(true);
    // An open conflict or restore question already holds the draft; only the scope moves back.
    if (this.store.conflictOpen() || this.timeline()?.hasOpenConfirmation())
      return this.store.restoreScope().then(() => false);
    // A second navigation while the question is open takes the same answer.
    return (this.leaving ??= this.askToLeave());
  }
  private async askToLeave(): Promise<boolean> {
    this.leaveRef = this.dialogs.open<boolean>(RequirementLeaveDialogComponent, {
      role: 'alertdialog',
      autoFocus: '[data-leave-cancel]',
      showCloseButton: false,
      size: 'md',
    });
    const answer = await firstValueFrom(this.leaveRef.closed$, { defaultValue: false });
    this.leaveRef = undefined;
    this.leaving = null;
    if (answer !== true) await this.store.restoreScope();
    return answer === true;
  }
}
