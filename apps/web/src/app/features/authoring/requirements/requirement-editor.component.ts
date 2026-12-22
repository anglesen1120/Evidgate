import { LiveAnnouncer } from '@angular/cdk/a11y';
import { DOCUMENT } from '@angular/common';
import {
  afterNextRender,
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  type ElementRef,
  inject,
  Injector,
  input,
  resource,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { Router } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import {
  FieldRequirementComponent,
  FormRequiredNoteComponent,
} from '../../../shared/forms/form-requirement.component';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { FormErrorSummaryComponent } from '../../../shared/forms/form-error-summary.component';
import { createFormFeedback, type FieldFeedback } from '../../../shared/forms/form-feedback';
import { FieldHintComponent } from '../../../shared/ui/forms/field-hint.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { AuthoringDataService } from '../authoring-data.service';
import { REQUIREMENT_KIND_LABELS, REQUIREMENTS_COPY } from './requirements.copy';
import { REQUIREMENT_KINDS, type RequirementKind, requirementDraft } from './requirements.model';
import { RequirementsRoute } from './requirements-route';
import { RequirementsStore } from './requirements.store';
import { RequirementEditorStore } from './requirement-editor.store';
import { featureChoices, parentChoices } from './requirement-editor-choices';
import { RequirementLeaveState } from './requirement-editor-leave';
import { addContractLimits, requirementFieldMessage } from './requirement-editor-validation';
import { RequirementReferenceFieldComponent } from './requirement-reference-field.component';
import {
  createRequirementForm,
  draftFromForm,
  formValueFromDraft,
  requirementBodyCount,
  type RequirementField,
} from './requirement-form';
import { REQUIREMENTS_EDITOR_COPY as copy } from './requirements-editor.copy';

type TextField = Exclude<RequirementField, 'kind'>;

function fieldLookup(fields: readonly FieldFeedback[]): Record<RequirementField, FieldFeedback> {
  const at = (name: RequirementField): FieldFeedback => {
    const field = fields.find((item) => item.id === `requirement-${name}`);
    if (!field) throw new Error(`Missing feedback field: ${name}`);
    return field;
  };
  return {
    kind: at('kind'),
    title: at('title'),
    parent_requirement_id: at('parent_requirement_id'),
    feature_node_id: at('feature_node_id'),
    external_ref: at('external_ref'),
    body: at('body'),
    reason: at('reason'),
  };
}

@Component({
  selector: 'app-requirement-editor',
  imports: [
    HlmButton,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    HlmDialogImports,
    FieldFeedbackComponent,
    FieldRequirementComponent,
    FormRequiredNoteComponent,
    FormErrorSummaryComponent,
    FieldHintComponent,
    RequestStateComponent,
    RetryAfterComponent,
    RequirementReferenceFieldComponent,
  ],
  templateUrl: './requirement-editor.component.html',
  styleUrl: './requirement-editor.component.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementEditorComponent {
  protected readonly editor = inject(RequirementEditorStore);
  protected readonly route = inject(RequirementsRoute);
  private readonly list = inject(RequirementsStore);
  private readonly authoring = inject(AuthoringDataService);
  private readonly viewport = inject(NarrowMutationPolicy);
  private readonly router = inject(Router);
  private readonly leave = inject(RequirementLeaveState);
  private readonly announcer = inject(LiveAnnouncer);
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);
  /** Null renders the create form; a value renders the saved requirement's editor. */
  readonly requirementId = input<string | null>(null);

  protected readonly copy = copy;
  protected readonly untitled = REQUIREMENTS_COPY.untitled;
  protected readonly kindLabels = REQUIREMENT_KIND_LABELS;
  protected readonly kinds = REQUIREMENT_KINDS;
  protected readonly headingId = 'requirement-editor-heading';
  protected readonly errorSummaryId = 'requirement-editor-errors';
  protected readonly kindLabel = (kind: string): string =>
    REQUIREMENT_KIND_LABELS[kind as RequirementKind] ?? kind;

  private readonly heading = viewChild<ElementRef<HTMLElement>>('heading');
  private readonly saveButton = viewChild<ElementRef<HTMLButtonElement>>('saveButton');
  private readonly refusal = viewChild<ElementRef<HTMLElement>>('refusal');
  private readonly savedNotice = viewChild<ElementRef<HTMLElement>>('savedNotice');

  protected readonly form = createRequirementForm(requirementDraft());
  protected readonly feedback = createFormFeedback([
    this.definition('kind', copy.kindLabel),
    this.definition('title', copy.titleLabel),
    this.definition('parent_requirement_id', copy.parentLabel),
    this.definition('feature_node_id', copy.featureLabel),
    this.definition('external_ref', copy.externalLabel, true),
    this.definition('body', copy.bodyLabel, true),
    this.definition('reason', copy.reasonLabel, true),
  ]);
  protected readonly fields = fieldLookup(this.feedback.fields);

  /** Whether this visitor gets write actions at all; `editor.editable` says if they apply now. */
  protected readonly writer = computed(
    () => this.route.canWrite() && this.viewport.canMutate() && !this.editor.removed(),
  );
  protected readonly canSave = computed(
    () => this.editor.editable() && !this.editor.busy() && !this.editor.waiting(),
  );
  protected readonly view = computed(() => this.editor.base()?.view);
  protected readonly latest = computed(() => this.editor.conflict()?.current ?? null);
  protected readonly retryable = computed(() => {
    const failure = this.editor.failure();
    const kind = failure?.kind;
    return failure && (kind === 'rate_limited' || kind === 'unavailable')
      ? { ...failure, kind }
      : null;
  });
  protected readonly refusedFields = computed(
    () => Object.keys(this.editor.fieldErrors()).length > 0,
  );
  protected readonly bodyCount = computed(() =>
    copy.bodyCount(requirementBodyCount(this.editor.draft()?.body ?? '')),
  );
  protected readonly loadStatus = computed<'loading' | 'ready' | 'error'>(() => {
    const status = this.editor.status();
    return status === 'idle' ? 'loading' : status;
  });
  protected readonly latestOpen = signal(false);
  protected readonly confirmOpen = signal(false);
  /** Save sent nothing, so there is no new version to announce; say why. */
  protected readonly unchanged = signal(false);
  /** This form saved an existing requirement; a creation is confirmed on the page it opens. */
  protected readonly savedInPlace = signal(false);

  protected readonly parents = computed(() =>
    parentChoices(this.list.rows(), this.requirementId()),
  );
  private readonly featureNodes = resource({
    params: () => (this.writer() ? this.route.scope()?.projectId : undefined),
    loader: ({ params, abortSignal }) => featureChoices(this.authoring, params, abortSignal),
  });
  protected readonly features = computed(() =>
    this.featureNodes.hasValue() ? this.featureNodes.value() : [],
  );
  protected readonly featuresFailed = computed(() => this.featureNodes.status() === 'error');

  constructor() {
    addContractLimits(this.form);
    // One instance serves every requirement, so what was said about the last one is dropped.
    effect(() => {
      this.requirementId();
      untracked(() => {
        this.feedback.reset();
        this.latestOpen.set(false);
        this.confirmOpen.set(false);
        this.unchanged.set(false);
      });
    });
    // The store owns the draft; the form holds a copy for the field rules.
    effect(() => {
      const draft = this.editor.draft();
      if (!draft) return;
      this.form.setValue(formValueFromDraft(draft));
      untracked(() => this.feedback.fields.forEach((field) => field.refresh()));
    });
    // A server refusal shows without waiting for the field to be visited.
    effect(() => {
      const refused = Object.keys(this.editor.fieldErrors()) as RequirementField[];
      untracked(() => refused.forEach((name) => this.fields[name].blur()));
    });
    this.focusCreated();
  }

  protected changeKind(value: unknown): void {
    const kind = REQUIREMENT_KINDS.find((known) => known === value);
    if (!kind) return;
    this.form.controls.kind.setValue(kind);
    this.publish('kind');
  }

  protected changeText(name: TextField, value: string): void {
    this.form.controls[name].setValue(value);
    this.publish(name);
  }

  protected type(name: TextField, event: Event): void {
    this.changeText(name, (event.target as HTMLInputElement | HTMLTextAreaElement).value);
  }

  protected async save(): Promise<void> {
    if (!this.canSave() || !this.viewport.allowsMutation()) return;
    this.feedback.submit();
    if (this.form.invalid) return;
    this.unchanged.set(false);
    this.savedInPlace.set(this.requirementId() !== null);
    const result = await this.editor.save();
    this.unchanged.set(result.kind === 'unchanged');
    if (result.kind === 'created' || result.kind === 'saved') {
      void this.announcer.announce(copy.saved(result.versionNo));
    }
    if (result.kind === 'saved' && !this.destroyRef.destroyed) {
      // Enter in a field near the top submits too, with the confirmation still below the fold.
      afterNextRender(
        () => this.savedNotice()?.nativeElement.scrollIntoView?.({ block: 'nearest' }),
        { injector: this.injector },
      );
    }
    if (result.kind === 'created') {
      const commands = this.route.commands('requirements', result.requirementId);
      if (commands) await this.leave.release(() => this.router.navigate([...commands]));
      return;
    }
    if (this.refusedFields()) {
      this.feedback.submit();
    } else if (result.kind !== 'abandoned' && !this.editor.conflict()) {
      this.restoreFocus();
    }
  }

  protected cancel(): void {
    this.unchanged.set(false);
    this.editor.discardDraft();
    this.feedback.reset();
  }

  protected keepDraft(): void {
    if (!this.editor.conflict()) return;
    this.closeDialog();
    this.editor.closeConflict();
    this.restoreFocus();
  }

  protected replaceDraft(): void {
    if (!this.latest() || !this.viewport.allowsMutation()) return;
    this.closeDialog();
    this.editor.useLatest();
    this.feedback.reset();
    this.restoreFocus();
  }

  private closeDialog(): void {
    this.latestOpen.set(false);
    this.confirmOpen.set(false);
  }

  private publish(name: RequirementField): void {
    this.unchanged.set(false);
    this.fields[name].refresh();
    this.editor.edit({ [name]: draftFromForm(this.form)[name] });
  }

  /** Disabling Save and closing the dialog both drop focus on the body; put it back. */
  private restoreFocus(): void {
    afterNextRender(
      () => {
        const active = this.document.activeElement;
        if (active && active !== this.document.body) return;
        const button = this.saveButton()?.nativeElement;
        if (button && !button.disabled) button.focus();
        else (this.editor.waiting() ? this.refusal() : this.heading())?.nativeElement.focus();
      },
      { injector: this.injector },
    );
  }

  /** Creating swaps in a new editor, so the Save button that had focus is gone. */
  private focusCreated(): void {
    let arriving = this.editor.savedVersionNo() !== null;
    afterRenderEffect(() => {
      const heading = this.heading();
      if (!arriving || !heading || !this.view()) return;
      arriving = false;
      if (this.document.activeElement === this.document.body) heading.nativeElement.focus();
    });
  }

  private definition(name: RequirementField, label: string, hinted = false) {
    return {
      id: `requirement-${name}`,
      label,
      ...(hinted ? { describedBy: `requirement-${name}-hint` } : {}),
      error: () =>
        requirementFieldMessage(
          name,
          this.form.controls[name].errors,
          () => this.editor.fieldErrors()[name],
        ),
    };
  }
}
