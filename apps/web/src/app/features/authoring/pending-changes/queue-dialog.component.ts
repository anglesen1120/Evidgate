import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  input,
  linkedSignal,
  output,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import type { ApiError } from '../../../core/http/api-error';
import { focusRefusalHeading } from '../../../shared/a11y/step-focus';
import type { FormFeedback } from '../../../shared/forms/form-feedback';
import { FormErrorSummaryComponent } from '../../../shared/forms/form-error-summary.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { VersionReasonFieldComponent } from '../editor/version-reason-field.component';
import { PENDING_COPY } from './pending-changes.copy';
import { queueRefusal } from './pending-changes.refusals';
import { PENDING_UI } from './pending-changes.ui-copy';

/** The id a queue dialog gives its reason field in its form feedback. */
export const QUEUE_REASON_FIELD = 'queue-reason';

/**
 * The shell of the merge and split dialogs. It stays open while the server refuses the change, so
 * what was entered is not lost; `done` closes it once the change is queued.
 */
@Component({
  selector: 'app-queue-dialog',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    HlmButton,
    HlmDialogImports,
    FormErrorSummaryComponent,
    InlineFeedbackComponent,
    VersionReasonFieldComponent,
  ],
  template: `
    <hlm-dialog
      [state]="done() ? 'closed' : 'open'"
      [autoFocus]="'[data-queue-first]'"
      [restoreFocus]="true"
      [closeOnOutsidePointerEvents]="false"
      [aria-label]="title()"
      (closed)="dismissed.emit()"
    >
      <hlm-dialog-content
        *hlmDialogPortal
        [showCloseButton]="false"
        [size]="'lg'"
        class="wrap-anywhere"
        data-queue-dialog
      >
        <header hlmDialogHeader class="border-b border-border pb-(--eg-space-4)">
          <h2 hlmDialogTitle>{{ title() }}</h2>
          <p hlmDialogDescription hlmDialogSubject>{{ description() }}</p>
        </header>
        <form
          class="grid min-w-0 gap-(--eg-space-4) p-(--eg-space-2)"
          novalidate
          [attr.aria-busy]="busy()"
          (submit)="send($event)"
        >
          <app-form-error-summary [summaryId]="'queue-errors'" [feedback]="feedback()" />
          <ng-content />
          @if (reasonField(); as field) {
            <app-version-reason-field
              [field]="field"
              [value]="reason()"
              [readOnly]="busy()"
              (valueChange)="reasonChange.emit($event)"
            />
          }
          @if (refusal(); as refused) {
            <div #refusalBox tabindex="-1" data-queue-refusal>
              <app-inline-feedback [tone]="'destructive'" [title]="refused.title" />
              @for (line of refused.lines; track line) {
                <p class="m-0 text-sm wrap-anywhere">{{ line }}</p>
              }
            </div>
          }
          <footer hlmDialogFooter class="border-t border-border pt-(--eg-space-4)">
            <button
              hlmBtn
              hlmDialogClose
              [variant]="'outline'"
              type="button"
              data-queue-cancel
              class="min-h-(--eg-control-touch)"
            >
              {{ copy.cancel }}
            </button>
            <button
              hlmBtn
              type="submit"
              data-queue-submit
              class="min-h-(--eg-control-touch) whitespace-normal"
              [disabled]="busy()"
            >
              {{ action() }}
            </button>
          </footer>
        </form>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class QueueDialogComponent {
  readonly title = input.required<string>();
  readonly description = input<string>(PENDING_UI.queueStructuralBody);
  readonly action = input.required<string>();
  readonly feedback = input.required<FormFeedback>();
  readonly reason = input.required<string>();
  readonly busy = input(false);
  readonly failure = input<ApiError | null>(null);
  readonly done = input(false);
  readonly reasonChange = output<string>();
  readonly submitted = output<void>();
  readonly dismissed = output<void>();
  protected readonly copy = PENDING_COPY;
  protected readonly refusal = computed(() => {
    const error = this.failure();
    return error ? queueRefusal(error) : null;
  });
  protected readonly reasonField = computed(() =>
    this.feedback().fields.find((field) => field.id === QUEUE_REASON_FIELD),
  );
  private readonly refusalBox = viewChild<ElementRef<HTMLElement>>('refusalBox');
  // Re-armed by each new answer; only a press of this dialog's submit can produce one.
  private readonly refusalFocus = linkedSignal(() => this.refusal() !== null);

  constructor() {
    focusRefusalHeading({
      request: this.refusalFocus,
      heading: this.refusalBox,
      afterRender: true,
    });
    // Focusing does not scroll a box the sticky footer covers, so it is centred explicitly.
    afterRenderEffect(() => {
      if (this.refusal()) this.refusalBox()?.nativeElement.scrollIntoView({ block: 'center' });
    });
  }
  protected send(event: Event): void {
    event.preventDefault();
    if (!this.busy() && this.feedback().submit()) this.submitted.emit();
  }
}
