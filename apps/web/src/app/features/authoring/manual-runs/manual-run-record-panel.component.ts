import {
  ChangeDetectionStrategy,
  Component,
  computed,
  type ElementRef,
  input,
  output,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { MANUAL_RUN_COPY, MANUAL_RUN_STATUS_LABELS } from './manual-runs.copy';
import { RUN_RESULT_COPY, savingText } from './manual-run.copy';
import { isArtifactUnavailable, isIdempotencyConflict, type Intent } from './manual-run.model';

/**
 * The note, the file tray (projected) and what became of the last press. A press is never shown as
 * saved here: an unanswered one offers the same request again or a re-read.
 */
@Component({
  selector: 'app-manual-run-record-panel',
  imports: [HlmButton, HlmInput, HlmLabel, InlineFeedbackComponent, RetryAfterComponent],
  template: `
    <h3 class="m-0 text-base font-semibold" id="manual-run-record-title">
      {{ hasLatest() ? copy.correct : copy.record }}
    </h3>
    @if (hasLatest()) {
      <p class="m-0 text-sm text-muted-foreground">{{ copy.correctHint }}</p>
    }
    <div class="grid min-w-0 gap-(--eg-space-1)">
      <label hlmLabel for="manual-run-note">{{ copy.noteOptional }}</label>
      <textarea
        #noteField
        hlmInput
        id="manual-run-note"
        rows="3"
        dir="auto"
        class="w-full min-w-0 text-base"
        [value]="note()"
        [readOnly]="readOnly()"
        [attr.aria-invalid]="noteError() ? true : null"
        [attr.aria-describedby]="noteError() ? 'manual-run-note-error' : null"
        (input)="noteChange.emit(noteField.value)"
        (keydown.escape)="leaveNote($event)"
      ></textarea>
      @if (noteError(); as error) {
        <p id="manual-run-note-error" class="m-0 text-sm text-(--eg-danger-fg)">{{ error }}</p>
      }
    </div>
    <ng-content />
    @if (intent(); as current) {
      <div
        data-intent
        [attr.data-intent-state]="current.state"
        class="grid min-w-0 gap-(--eg-space-2)"
      >
        @switch (current.state) {
          @case ('sending') {
            <p class="m-0 text-sm" data-saving>{{ saving() }}</p>
          }
          @case ('unknown') {
            @if (retryLater(); as failure) {
              <app-retry-after
                [kind]="failure.kind === 'unavailable' ? 'unavailable' : 'rate_limited'"
                [retryAfterSeconds]="failure.retryAfterSeconds"
                [retryEligible]="true"
                [code]="failure.code"
                [requestId]="failure.requestId"
                (retry)="retry.emit()"
              />
            }
            <app-inline-feedback [tone]="'destructive'" [title]="copy.unknown">
              <div class="mt-(--eg-space-2) flex flex-wrap gap-(--eg-space-2)">
                @if (!retryLater()) {
                  <button
                    #retryButton
                    hlmBtn
                    type="button"
                    data-retry-result
                    class="min-h-(--eg-control-touch)"
                    (click)="retry.emit()"
                  >
                    {{ retryLabel }}
                  </button>
                }
                <button
                  hlmBtn
                  type="button"
                  data-reread
                  [variant]="'outline'"
                  class="min-h-(--eg-control-touch)"
                  (click)="reread.emit()"
                >
                  {{ copy.reread }}
                </button>
              </div>
            </app-inline-feedback>
          }
          @case ('refused') {
            <app-inline-feedback
              [tone]="'destructive'"
              [title]="refusal()"
              [description]="detail()"
            >
              @if (conflict()) {
                <button
                  #retryButton
                  hlmBtn
                  type="button"
                  data-reread
                  [variant]="'outline'"
                  class="mt-(--eg-space-2) min-h-(--eg-control-touch)"
                  (click)="reread.emit()"
                >
                  {{ copy.reread }}
                </button>
              }
            </app-inline-feedback>
          }
        }
      </div>
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'grid min-w-0 gap-(--eg-space-3)',
    role: 'group',
    'aria-labelledby': 'manual-run-record-title',
  },
})
export class ManualRunRecordPanelComponent {
  readonly note = input.required<string>();
  readonly noteError = input<string | null>(null);
  readonly hasLatest = input.required<boolean>();
  readonly intent = input<Intent | null>(null);
  /** True while a press is unanswered: the body it froze must not be edited. */
  readonly readOnly = input(false);
  readonly noteChange = output<string>();
  readonly retry = output<void>();
  readonly reread = output<void>();
  readonly escape = output<void>();

  protected readonly copy = RUN_RESULT_COPY;
  protected readonly retryLabel = MANUAL_RUN_COPY.retry;
  protected readonly saving = computed(() => {
    const intent = this.intent();
    return intent ? savingText(MANUAL_RUN_STATUS_LABELS[intent.status]) : '';
  });
  protected readonly retryLater = computed(() => {
    const failure = this.intent()?.error;
    return failure?.kind === 'rate_limited' ||
      (failure?.kind === 'unavailable' && failure.retryAfterSeconds !== null)
      ? failure
      : null;
  });
  protected readonly conflict = computed(() => isIdempotencyConflict(this.intent()?.error));
  protected readonly refusal = computed(() => {
    const failure = this.intent()?.error;
    if (isArtifactUnavailable(failure)) return this.copy.artifactUnavailable;
    if (isIdempotencyConflict(failure)) return this.copy.idempotencyConflict;
    return this.copy.refused;
  });
  protected readonly detail = computed(() => {
    const failure = this.intent()?.error;
    return !failure || isArtifactUnavailable(failure) || isIdempotencyConflict(failure)
      ? undefined
      : failure.message;
  });

  private readonly noteField = viewChild.required<ElementRef<HTMLTextAreaElement>>('noteField');
  private readonly retryButton = viewChild<ElementRef<HTMLButtonElement>>('retryButton');

  focusNote(): void {
    this.noteField().nativeElement.focus();
  }

  /** The control that resolves an unconfirmed press; false when none is shown. */
  focusRetry(): boolean {
    const button = this.retryButton()?.nativeElement;
    button?.focus();
    return button !== undefined;
  }

  protected leaveNote(event: Event): void {
    event.preventDefault();
    this.escape.emit();
  }
}
