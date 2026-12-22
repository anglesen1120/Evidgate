import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';

import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { createFormFeedback } from '../../../shared/forms/form-feedback';
import {
  FieldRequirementComponent,
  FormRequiredNoteComponent,
} from '../../../shared/forms/form-requirement.component';
import { FormErrorSummaryComponent } from '../../../shared/forms/form-error-summary.component';
import { DesktopRequiredNoticeComponent, NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { requirementBodyCount, requirementFieldErrors } from './requirement-form';
import { RequirementCoverageStore } from './requirement-coverage.store';
import { RequirementLinkCompareComponent } from './requirement-link-compare.component';
import { REQUIREMENT_LINK_REVIEW_COPY } from './requirement-link-review.copy';
import { linkState } from './requirement-link-state';
import { RequirementsRoute } from './requirements-route';

export type LinkReviewMode = 'relink' | 'dismiss';

const REASON_ID = 'requirement-dismiss-reason';
// Counted like the server counts it: NFC code points.
const REASON_LIMIT = 500;

/**
 * Relinks one stale link to the current version, or dismisses its change with a reason, after the
 * old and current texts are on screen. A refusal that moved the data asks for a fresh review.
 */
@Component({
  selector: 'app-requirement-link-review-dialog',
  imports: [
    HlmButton,
    HlmDialogImports,
    HlmInput,
    HlmLabel,
    FieldFeedbackComponent,
    FieldRequirementComponent,
    FormRequiredNoteComponent,
    FormErrorSummaryComponent,
    DesktopRequiredNoticeComponent,
    RequirementLinkCompareComponent,
  ],
  templateUrl: './requirement-link-review-dialog.component.html',
  styleUrl: './requirement-link-review-dialog.component.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementLinkReviewDialogComponent {
  private readonly coverage = inject(RequirementCoverageStore);
  private readonly route = inject(RequirementsRoute);
  private readonly policy = inject(NarrowMutationPolicy);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  readonly linkId = input.required<string>();
  readonly mode = input.required<LinkReviewMode>();
  readonly done = output<void>();

  protected readonly copy = REQUIREMENT_LINK_REVIEW_COPY;
  protected readonly reasonId = REASON_ID;
  /** Read live, so a re-read after a refusal is what the dialog shows. */
  protected readonly target = computed(
    () => this.coverage.view()?.targets.find((entry) => entry.link_id === this.linkId()) ?? null,
  );
  protected readonly headNo = computed(() => this.coverage.view()?.head_version_no ?? null);
  protected readonly stale = computed(() => {
    const target = this.target();
    return target !== null && linkState(target) === 'changed';
  });
  protected readonly reviewed = computed(
    () => this.mode() === 'dismiss' && this.target()?.review != null,
  );
  protected readonly busy = computed(() => this.coverage.linkBusy());
  private readonly failure = computed(() => this.coverage.staleFailure());
  protected readonly needsReview = computed(() => {
    const kind = this.failure()?.kind;
    return kind === 'precondition_failed' || kind === 'conflict';
  });
  protected readonly blocked = computed<'permission' | 'desktop' | null>(() => {
    if (!this.route.canWrite()) return 'permission';
    return this.policy.canMutate() ? null : 'desktop';
  });
  protected readonly actionable = computed(() => this.stale() && !this.reviewed());

  private readonly compare = viewChild(RequirementLinkCompareComponent);
  private readonly reasonInput = viewChild<ElementRef<HTMLTextAreaElement>>('reasonInput');
  protected readonly canConfirm = computed(
    () =>
      this.actionable() &&
      this.compare()?.seen() != null &&
      !this.needsReview() &&
      this.blocked() === null,
  );

  protected readonly reason = signal('');
  private readonly serverReason = computed(() => {
    const failure = this.failure();
    return failure ? (requirementFieldErrors(failure).reason ?? null) : null;
  });
  protected readonly feedback = createFormFeedback([
    {
      id: REASON_ID,
      label: this.copy.reason,
      hint: this.copy.reasonHint,
      error: () => this.reasonError(),
    },
  ]);

  protected readonly failureText = computed(() => {
    const failure = this.failure();
    if (!failure || this.needsReview() || this.serverReason() !== null) return null;
    if (failure.kind === 'forbidden') return this.copy.forbidden;
    if (failure.kind === 'not_found') return this.copy.gone;
    return this.mode() === 'relink' && failure.kind === 'validation'
      ? this.copy.targetGone
      : this.copy.failed;
  });

  constructor() {
    // A refusal left by an earlier dialog says nothing about this link.
    this.coverage.dismissStaleFailure();
  }

  protected onReason(value: string): void {
    this.reason.set(value);
    // The server judged the previous text, not this one.
    if (this.serverReason() !== null) this.coverage.dismissStaleFailure();
    this.feedback.fields.forEach((field) => field.refresh());
  }

  /** The visitor asks to read what is current now; confirming stays off until it is shown. */
  protected reviewAgain(): void {
    this.coverage.dismissStaleFailure();
    this.compare()?.reload();
    afterNextRender(() => this.compare()?.focusHeading(), { injector: this.injector });
  }

  protected async confirm(): Promise<void> {
    const target = this.target();
    const seen = this.compare()?.seen();
    if (this.busy() || !target || !seen || !this.canConfirm() || !this.policy.allowsMutation()) {
      return;
    }
    const dismissing = this.mode() === 'dismiss';
    if (dismissing && !this.feedback.submit()) {
      this.reasonInput()?.nativeElement.focus();
      return;
    }
    const saved = dismissing
      ? await this.coverage.dismiss(
          target.link_id,
          target.version_id,
          seen.head_version_id,
          this.reason().trim(),
        )
      : await this.coverage.relink(target.link_id, target.version_id, seen.head_version_id);
    if (saved) this.done.emit();
    else this.focusRefusal();
  }

  /** The confirm button can be disabled by the refusal, so focus moves to what explains it. */
  private focusRefusal(): void {
    afterNextRender(
      () => {
        if (this.serverReason() !== null) return this.reasonInput()?.nativeElement.focus();
        this.host.nativeElement.querySelector<HTMLElement>('[data-review-again]')?.focus();
      },
      { injector: this.injector },
    );
  }

  private reasonError(): string | null {
    const text = this.reason().trim();
    if (text === '') return this.copy.reasonRequired;
    if (requirementBodyCount(text) > REASON_LIMIT) return this.copy.reasonTooLong;
    switch (this.serverReason()) {
      case null:
        return null;
      case 'required':
        return this.copy.reasonRequired;
      case 'too_long':
        return this.copy.reasonTooLong;
      case 'secret_value_detected':
        return this.copy.reasonSecret;
      default:
        return this.copy.reasonInvalid;
    }
  }
}
