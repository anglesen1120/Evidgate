import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';

import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { createFormFeedback } from '../../../shared/forms/form-feedback';
import { FieldRequirementComponent } from '../../../shared/forms/form-requirement.component';
import { RetryAfterComponent } from '../../../shared/ui/conflict';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { consentFailureText, consentRequestIdText } from './ai-consent.model';
import { AiConsentStore } from './ai-consent.store';

const REASON_ID = 'ai-consent-withdraw-reason';
// The close schema states the bound only in prose; the server counts NFC code points.
const REASON_LIMIT = 256;

/** Asks for the recorded reason before the organization's consent is withdrawn. */
@Component({
  selector: 'app-ai-consent-withdraw-dialog',
  imports: [
    FieldFeedbackComponent,
    FieldRequirementComponent,
    HlmButton,
    HlmDialogImports,
    HlmInput,
    HlmLabel,
    InlineFeedbackComponent,
    RetryAfterComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="opened() ? 'open' : 'closed'"
      [role]="'alertdialog'"
      [aria-modal]="true"
      [closeOnOutsidePointerEvents]="false"
      [disableClose]="true"
      [restoreFocus]="false"
      [autoFocus]="'[data-ai-consent-cancel]'"
      (closed)="finishClose()"
    >
      <hlm-dialog-content
        *hlmDialogPortal
        [showCloseButton]="false"
        data-ai-consent-dialog
        class="wrap-anywhere"
        (keydown.escape)="escape($event)"
      >
        <header hlmDialogHeader>
          <h2 hlmDialogTitle i18n="@@authoring.ai-consent.withdraw-title">Withdraw AI consent?</h2>
        </header>
        <p hlmDialogDescription i18n="@@authoring.ai-consent.withdraw-body">
          AI stops for the whole organization until consent is given again. Cases already written
          are kept.
        </p>
        @for (field of feedback.fields; track field.id) {
          <div class="grid gap-2">
            <label hlmLabel [for]="field.id" class="flex items-center gap-1">
              {{ field.label }}
              <app-field-requirement [required]="true" />
            </label>
            <p class="m-0 text-sm text-muted-foreground" [id]="field.hintId">{{ field.hint }}</p>
            <textarea
              hlmInput
              #reasonInput
              rows="3"
              class="min-h-20 w-full"
              aria-required="true"
              [id]="field.id"
              [value]="reason()"
              [readOnly]="store.busy()"
              [aria-describedby]="field.describedBy()"
              [attr.aria-invalid]="field.ariaInvalid()"
              (input)="reason.set(reasonInput.value)"
              (blur)="field.blur()"
            ></textarea>
            <app-field-feedback [field]="field" />
          </div>
        }
        @if (store.failure(); as failure) {
          <app-inline-feedback
            data-ai-consent-dialog-error
            [tone]="'destructive'"
            [title]="failureText(failure)"
            [description]="requestIdText(failure.error.requestId)"
          />
          @if (store.throttled(); as error) {
            <app-retry-after
              [kind]="error.kind === 'unavailable' ? 'unavailable' : 'rate_limited'"
              [retryAfterSeconds]="error.retryAfterSeconds"
              [retryEligible]="store.retryWait.ready()"
              [busy]="store.busy()"
              (retry)="submit()"
            />
          }
        }
        <footer hlmDialogFooter class="mt-3">
          <button
            hlmBtn
            type="button"
            data-ai-consent-cancel
            [variant]="'outline'"
            class="max-md:min-h-(--eg-control-touch) aria-disabled:opacity-50"
            [attr.aria-disabled]="store.busy()"
            (click)="close()"
            i18n="@@authoring.ai-consent.withdraw-cancel"
          >
            Keep AI on
          </button>
          @if (store.throttled() === null) {
            <button
              hlmBtn
              type="button"
              data-ai-consent-confirm
              [variant]="'destructive'"
              class="max-md:min-h-(--eg-control-touch) aria-disabled:opacity-50"
              [attr.aria-disabled]="!available()"
              [attr.aria-busy]="store.busy()"
              (click)="submit()"
            >
              @if (store.busy()) {
                <ng-container i18n="@@authoring.ai-consent.withdrawing">Withdrawing…</ng-container>
              } @else {
                <ng-container i18n="@@authoring.ai-consent.withdraw">Withdraw consent</ng-container>
              }
            </button>
          }
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class AiConsentWithdrawDialogComponent {
  protected readonly store = inject(AiConsentStore);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);

  readonly consentId = input.required<string>();
  /** True when the opener is gone and the caller has to place focus. */
  readonly closed = output<boolean>();

  protected readonly reasonId = REASON_ID;
  protected readonly reason = signal('');
  protected readonly feedback = createFormFeedback([
    {
      id: REASON_ID,
      label: $localize`:@@authoring.ai-consent.reason:Reason`,
      hint: $localize`:@@authoring.ai-consent.reason-hint:Recorded in the audit log. Up to 256 characters.`,
      error: () => this.reasonError(),
    },
  ]);
  protected readonly available = computed(() => {
    const view = this.store.view();
    return (
      !this.store.busy() &&
      this.store.retryWait.ready() &&
      view.kind === 'active' &&
      view.row.id === this.consentId()
    );
  });
  protected readonly failureText = consentFailureText;
  protected readonly requestIdText = consentRequestIdText;
  protected readonly opened = signal(true);
  private done = false;
  private readonly opener =
    this.document.activeElement instanceof HTMLElement ? this.document.activeElement : null;

  constructor() {
    // A narrow screen takes no changes: leave, rather than keep a button that does nothing.
    effect(() => {
      if (this.store.viewport.canMutate() || this.store.busy()) return;
      untracked(() => this.close());
    });
  }

  protected async submit(): Promise<void> {
    if (!this.opened() || !this.available()) return;
    if (!this.feedback.submit()) {
      this.document.getElementById(REASON_ID)?.focus();
      return;
    }
    if (!(await this.store.withdraw(this.consentId(), this.reason().trim()))) {
      // The wait panel replaces the confirm button: keep focus inside, on the safe choice.
      if (this.store.throttled() !== null) {
        this.document.querySelector<HTMLElement>('[data-ai-consent-cancel]')?.focus();
      }
      return;
    }
    if (this.destroyRef.destroyed) return;
    this.done = true;
    this.opened.set(false);
  }

  protected close(): void {
    if (!this.store.busy()) this.opened.set(false);
  }

  protected escape(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    this.close();
  }

  protected finishClose(): void {
    // On a narrow screen the opener is about to be replaced, so the status line takes focus.
    const kept = !this.done && this.store.viewport.canMutate();
    const back = kept && this.opener?.isConnected ? this.opener : null;
    back?.focus();
    this.closed.emit(back === null);
  }

  private reasonError(): string | null {
    const value = this.reason().trim().normalize('NFC');
    if (value.length === 0) {
      return $localize`:@@authoring.ai-consent.reason-required:Enter a reason for withdrawing consent.`;
    }
    return [...value].length > REASON_LIMIT
      ? $localize`:@@authoring.ai-consent.reason-long:Use 256 characters or fewer.`
      : null;
  }
}
