import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  output,
  signal,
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
import { RequirementHistoryStore } from './requirement-history.store';
import { REQUIREMENT_HISTORY_COPY } from './requirement-history.copy';

const REASON_ID = 'requirement-restore-reason';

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
  protected readonly policy = inject(NarrowMutationPolicy);
  readonly version = input.required<RequirementVersionDto>();
  readonly closed = output<void>();

  protected readonly copy = REQUIREMENT_HISTORY_COPY;
  protected readonly titleId = 'requirement-restore-title';
  protected readonly descriptionId = 'requirement-restore-description';
  protected readonly reasonId = REASON_ID;

  /** Kept across a failed attempt so the user does not retype it after a 412. */
  protected readonly reason = signal('');
  protected readonly conflictDismissed = signal(false);
  protected readonly feedback = createFormFeedback([
    {
      id: REASON_ID,
      label: this.copy.reasonRequired,
      hint: this.copy.reasonHint,
      error: () => (this.reason().trim().length > 0 ? null : this.copy.reasonError),
    },
  ]);

  protected readonly conflict = computed(() => {
    const failure = this.history.restoreFailure();
    if (failure?.kind !== 'precondition_failed') return null;
    return conflictFromError(failure, { reason: this.reason() }, { reason: this.copy.reason });
  });
  protected readonly conflictOpen = computed(
    () => this.conflict() !== null && !this.conflictDismissed(),
  );
  protected readonly failed = computed(() => {
    const failure = this.history.restoreFailure();
    return failure !== null && failure.kind !== 'precondition_failed';
  });

  protected onReason(value: string): void {
    this.reason.set(value);
    this.conflictDismissed.set(false);
    this.feedback.fields.forEach((field) => field.refresh());
  }

  protected dismissConflict(): void {
    this.conflictDismissed.set(true);
  }

  protected close(): void {
    this.closed.emit();
  }

  protected async submit(): Promise<void> {
    if (!this.policy.allowsMutation() || !this.history.canRestore()) return;
    if (!this.feedback.submit()) return;
    const restored = await this.history.restore(this.version().version_id, this.reason().trim());
    if (restored) this.closed.emit();
  }
}
