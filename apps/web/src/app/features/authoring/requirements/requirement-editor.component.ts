import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule, ReactiveFormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { FormErrorSummaryComponent } from '../../../shared/forms/form-error-summary.component';
import { createFormFeedback, type FieldFeedback } from '../../../shared/forms/form-feedback';
import { FieldHintComponent } from '../../../shared/ui/forms/field-hint.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { REQUIREMENT_KIND_LABELS } from './requirements.copy';
import { REQUIREMENT_KINDS, requirementDraft } from './requirements.model';
import { RequirementsRoute } from './requirements-route';
import { RequirementEditorStore } from './requirement-editor.store';
import {
  createRequirementForm,
  draftFromForm,
  formValueFromDraft,
  requirementBodyCount,
} from './requirement-form';
import { REQUIREMENTS_EDITOR_COPY as copy } from './requirements-editor.copy';

type EditorField =
  | 'kind'
  | 'title'
  | 'parent_requirement_id'
  | 'feature_node_id'
  | 'external_ref'
  | 'body'
  | 'reason';

function fieldLookup(fields: readonly FieldFeedback[]): Record<EditorField, FieldFeedback> {
  const at = (name: EditorField): FieldFeedback => {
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
    FormsModule,
    ReactiveFormsModule,
    HlmButton,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    HlmDialogImports,
    FieldFeedbackComponent,
    FormErrorSummaryComponent,
    FieldHintComponent,
    RequestStateComponent,
  ],
  templateUrl: './requirement-editor.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementEditorComponent {
  protected readonly editor = inject(RequirementEditorStore);
  protected readonly route = inject(RequirementsRoute);
  private readonly viewport = inject(NarrowMutationPolicy);
  private readonly router = inject(Router);
  /** Null renders the create form; a value renders the saved requirement's editor. */
  readonly requirementId = input<string | null>(null);

  protected readonly copy = copy;
  protected readonly kindLabels = REQUIREMENT_KIND_LABELS;
  protected readonly kinds = REQUIREMENT_KINDS;
  protected readonly headingId = 'requirement-editor-heading';
  protected readonly conflictTitleId = 'requirement-editor-conflict-title';
  protected readonly errorSummaryId = 'requirement-editor-errors';

  protected readonly form = createRequirementForm(requirementDraft());
  private readonly feedback = createFormFeedback([
    this.definition('kind', copy.kindLabel),
    this.definition('title', copy.titleLabel),
    this.definition('parent_requirement_id', copy.parentLabel),
    this.definition('feature_node_id', copy.featureLabel),
    this.definition('external_ref', copy.externalLabel),
    this.definition('body', copy.bodyLabel),
    this.definition('reason', copy.reasonLabel),
  ]);
  protected readonly fields = fieldLookup(this.feedback.fields);
  protected readonly feedbackSummary = this.feedback;

  protected readonly editable = computed(
    () => this.route.canWrite() && this.viewport.canMutate() && !this.editor.removed(),
  );
  protected readonly canSave = computed(
    () => this.editable() && !this.editor.busy() && this.editor.conflict() === null,
  );
  protected readonly view = computed(() => this.editor.base()?.view);
  protected readonly latest = computed(() => this.editor.conflict()?.current ?? null);
  protected readonly bodyCount = computed(() =>
    copy.bodyCount(requirementBodyCount(this.editor.draft()?.body ?? '')),
  );
  protected readonly loadStatus = computed<'loading' | 'ready' | 'error'>(() => {
    const status = this.editor.status();
    return status === 'idle' ? 'loading' : status;
  });
  protected readonly latestOpen = signal(false);
  protected readonly confirmOpen = signal(false);

  constructor() {
    // The store owns the draft; the form mirrors it. Patching only when the values
    // differ keeps caret position and avoids a valueChanges loop.
    effect(() => {
      const draft = this.editor.draft();
      if (!draft) return;
      const next = formValueFromDraft(draft);
      if (JSON.stringify(this.form.getRawValue()) !== JSON.stringify(next)) {
        this.form.patchValue(next, { emitEvent: false });
      }
    });
    this.form.valueChanges.pipe(takeUntilDestroyed()).subscribe(() => {
      this.feedback.fields.forEach((field) => field.refresh());
      if (this.editor.canEdit() && this.editor.conflict() === null) {
        this.editor.edit(draftFromForm(this.form));
      }
    });
  }

  protected async save(): Promise<void> {
    if (!this.canSave() || !this.viewport.allowsMutation() || !this.editor.canEdit()) return;
    if (!this.feedback.submit()) return;
    this.editor.edit(draftFromForm(this.form));
    const result = await this.editor.save();
    if (result.kind !== 'created') return;
    const commands = this.route.commands('requirements', result.requirementId);
    if (commands) await this.router.navigate([...commands]);
  }

  protected cancel(): void {
    this.editor.discardDraft();
    this.feedback.reset();
  }

  protected keepDraft(): void {
    this.latestOpen.set(false);
    this.confirmOpen.set(false);
    this.editor.closeConflict();
  }

  protected showLatest(): void {
    this.latestOpen.set(true);
  }

  protected askReplace(): void {
    this.confirmOpen.set(true);
  }

  protected replaceDraft(): void {
    if (!this.latest() || !this.viewport.allowsMutation()) return;
    this.editor.useLatest();
    this.latestOpen.set(false);
    this.confirmOpen.set(false);
    this.feedback.reset();
  }

  private definition(name: EditorField, label: string) {
    return { id: `requirement-${name}`, label, error: () => this.errorFor(name) };
  }

  private errorFor(name: EditorField): string | null {
    const errors = this.form.controls[name].errors;
    if (!errors) return null;
    if (errors['required']) return copy.errorRequired;
    if (errors['knownKind']) return copy.errorKind;
    if (errors['pattern']) return copy.errorReference;
    if (errors['bodyLimit']) return copy.errorBodyLimit;
    return null;
  }
}
