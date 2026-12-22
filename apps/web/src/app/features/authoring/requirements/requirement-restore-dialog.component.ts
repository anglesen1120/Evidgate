import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import type { RequirementVersionDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { createFormFeedback } from '../../../shared/forms/form-feedback';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { FormErrorSummaryComponent } from '../../../shared/forms/form-error-summary.component';
import {
  FieldRequirementComponent,
  FormRequiredNoteComponent,
} from '../../../shared/forms/form-requirement.component';
import { ConflictDialogComponent } from '../../../shared/ui/conflict/conflict-dialog.component';
import { conflictFromError } from '../../../shared/ui/conflict/conflict-details';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { RequirementEditorStore } from './requirement-editor.store';
import { requirementBodyCount, requirementFieldErrors } from './requirement-form';
import { RequirementHistoryStore } from './requirement-history.store';
import { REQUIREMENT_HISTORY_COPY } from './requirement-history.copy';

const REASON_ID = 'requirement-restore-reason';
// Counted like the server counts it: NFC code points.
const REASON_LIMIT = 500;

@Component({
  selector: 'app-requirement-restore-dialog',
  imports: [
    HlmButton,
    HlmDialogImports,
    HlmInput,
    HlmLabel,
    FieldFeedbackComponent,
    FieldRequirementComponent,
    FormErrorSummaryComponent,
    FormRequiredNoteComponent,
    ConflictDialogComponent,
  ],
  templateUrl: './requirement-restore-dialog.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementRestoreDialogComponent {
  protected readonly history = inject(RequirementHistoryStore);
  private readonly editor = inject(RequirementEditorStore);
  private readonly policy = inject(NarrowMutationPolicy);
  readonly version = input.required<RequirementVersionDto>();
  readonly closed = output<void>();
  private readonly reasonInput = viewChild<ElementRef<HTMLTextAreaElement>>('reasonInput');

  protected readonly copy = REQUIREMENT_HISTORY_COPY;
  protected readonly reasonId = REASON_ID;
  protected readonly headVersionNo = computed(() => this.editor.base()?.view.head_version_no);

  /** Kept across a failed attempt so the user does not retype it after a 412. */
  protected readonly reason = signal('');
  /** Set once the conflict was dismissed, so the dialog still says why nothing was restored. */
  protected readonly conflictSeen = signal(false);
  private readonly serverReason = computed(() => {
    const failure = this.history.restoreFailure();
    return failure ? (requirementFieldErrors(failure).reason ?? null) : null;
  });
  protected readonly feedback = createFormFeedback([
    {
      id: REASON_ID,
      label: this.copy.reasonRequired,
      hint: this.copy.reasonHint,
      error: () => this.reasonError(),
    },
  ]);

  protected readonly conflict = computed(() => {
    const failure = this.history.restoreFailure();
    if (failure?.kind !== 'precondition_failed') return null;
    return conflictFromError(failure, { reason: this.reason() }, { reason: this.copy.reason });
  });
  protected readonly failed = computed(() => {
    const failure = this.history.restoreFailure();
    return (
      failure !== null && failure.kind !== 'precondition_failed' && this.serverReason() === null
    );
  });

  constructor() {
    // A refusal left by an earlier dialog says nothing about this one.
    this.history.dismissRestoreFailure();
  }

  protected onReason(value: string): void {
    this.reason.set(value);
    // The server judged the previous text, not this one.
    if (this.serverReason() !== null) this.history.dismissRestoreFailure();
    this.feedback.fields.forEach((field) => field.refresh());
  }

  protected dismissConflict(): void {
    this.conflictSeen.set(true);
    this.history.dismissRestoreFailure();
  }

  protected close(): void {
    this.closed.emit();
  }

  protected async submit(): Promise<void> {
    if (!this.policy.allowsMutation() || !this.history.canRestore()) return;
    if (!this.feedback.submit()) return;
    this.conflictSeen.set(false);
    const restored = await this.history.restore(this.version().version_id, this.reason().trim());
    if (restored) this.closed.emit();
    // The pressed button was disabled meanwhile, which drops focus; a conflict takes its own.
    else if (this.conflict() === null) this.reasonInput()?.nativeElement.focus();
  }

  private reasonError(): string | null {
    const text = this.reason().trim();
    if (text === '') return this.copy.reasonError;
    if (requirementBodyCount(text) > REASON_LIMIT) return this.copy.reasonTooLong;
    switch (this.serverReason()) {
      case null:
        return null;
      case 'required':
        return this.copy.reasonError;
      case 'length':
      case 'too_large':
        return this.copy.reasonTooLong;
      default:
        return this.copy.reasonRefused;
    }
  }
}
