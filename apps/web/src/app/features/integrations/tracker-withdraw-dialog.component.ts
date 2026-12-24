import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmIcon } from '@evidgate/ui/icon';
import type { TrackerProviderId } from '../../core/data/tracker-data.service';
import { RetryAfterComponent } from '../../shared/ui/conflict';
import { NarrowMutationPolicy } from '../../shared/ui/narrow/narrow-mutation-policy';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import {
  TRACKER_DISCONNECT_COPY,
  TRACKER_WITHDRAW_COPY,
  TRACKER_WRITE_COPY,
} from './tracker-page.copy';
import { TRACKER_PROVIDER_NAMES } from './tracker-work.copy';
import { TrackerWriteStore, type TrackerWithdrawFailure } from './tracker-write.store';

function failureText(failure: Exclude<TrackerWithdrawFailure, { kind: 'throttled' }>): string {
  switch (failure.kind) {
    case 'forbidden':
      return TRACKER_WRITE_COPY.forbidden;
    case 'unknown':
      return TRACKER_WITHDRAW_COPY.unknown(failure.requestId);
    case 'failed':
      return TRACKER_WITHDRAW_COPY.failed;
  }
}

/** Asks before issue creation is withdrawn: it also erases the access the connection reads with. */
@Component({
  selector: 'app-tracker-withdraw-dialog',
  imports: [HlmButton, HlmDialogImports, HlmIcon, InlineFeedbackComponent, RetryAfterComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="opened() ? 'open' : 'closed'"
      [role]="'alertdialog'"
      [closeOnOutsidePointerEvents]="false"
      [disableClose]="true"
      [restoreFocus]="false"
      [autoFocus]="'[data-tracker-cancel]'"
      [aria-label]="title()"
      (closed)="finishClose()"
    >
      <hlm-dialog-content
        *hlmDialogPortal
        [showCloseButton]="false"
        data-tracker-dialog
        class="wrap-anywhere"
        (keydown.escape)="escape($event)"
      >
        <header hlmDialogHeader>
          <h2 hlmDialogTitle class="flex items-center gap-2">
            <hlm-icon [name]="'lucideTriangleAlert'" class="size-5 text-(--eg-danger-fg)" />
            {{ title() }}
          </h2>
        </header>
        <p hlmDialogDescription>{{ body() }}</p>
        @if (store.withdrawFailure(); as failure) {
          @if (failure.kind === 'throttled') {
            <app-retry-after
              [kind]="'rate_limited'"
              [retryAfterSeconds]="failure.retryAfterSeconds"
              [retryEligible]="store.withdrawRetryReady()"
              [busy]="store.withdrawing()"
              (retry)="retry()"
            />
          } @else {
            <app-inline-feedback
              data-tracker-dialog-error
              [tone]="'destructive'"
              [title]="failureText(failure)"
            />
          }
        }
        @if (!viewport.canMutate()) {
          <p class="m-0 text-sm text-muted-foreground" id="tracker-withdraw-narrow">
            {{ copy.narrow }}
          </p>
        }
        <footer hlmDialogFooter class="mt-3">
          <button
            hlmBtn
            type="button"
            data-tracker-cancel
            [variant]="'outline'"
            class="max-md:min-h-(--eg-control-touch) aria-disabled:opacity-50"
            [attr.aria-disabled]="store.withdrawing()"
            (click)="close()"
          >
            {{ cancelLabel }}
          </button>
          <button
            #confirmButton
            hlmBtn
            type="button"
            data-tracker-confirm
            [variant]="'destructive'"
            class="max-md:min-h-(--eg-control-touch) aria-disabled:opacity-50"
            [attr.aria-describedby]="viewport.canMutate() ? null : 'tracker-withdraw-narrow'"
            [attr.aria-disabled]="
              store.withdrawing() || !store.withdrawRetryReady() || !viewport.canMutate()
            "
            [attr.aria-busy]="store.withdrawing()"
            (click)="submit()"
          >
            {{ store.withdrawing() ? copy.busy : copy.confirm }}
          </button>
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class TrackerWithdrawDialogComponent {
  protected readonly store = inject(TrackerWriteStore);
  protected readonly viewport = inject(NarrowMutationPolicy);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  private readonly confirmButton = viewChild<ElementRef<HTMLButtonElement>>('confirmButton');

  readonly provider = input.required<TrackerProviderId>();
  /** True when the caller has to move focus to the card. */
  readonly dismissed = output<boolean>();

  protected readonly copy = TRACKER_WITHDRAW_COPY;
  protected readonly cancelLabel = TRACKER_DISCONNECT_COPY.cancel;
  private readonly name = computed(() => TRACKER_PROVIDER_NAMES[this.provider()]);
  protected readonly title = computed(() => this.copy.title(this.name()));
  protected readonly body = computed(() => this.copy.body(this.name()));
  protected readonly failureText = failureText;
  protected readonly opened = signal(true);
  private done = false;
  private readonly opener =
    this.document.activeElement instanceof HTMLElement ? this.document.activeElement : null;

  /** The retry panel unmounts while the retry runs; the Withdraw button stays, so focus moves there. */
  protected retry(): void {
    this.confirmButton()?.nativeElement.focus();
    void this.submit();
  }

  protected async submit(): Promise<void> {
    if (!this.opened() || !(await this.store.confirmWithdraw())) return;
    if (this.destroyRef.destroyed) return;
    this.done = true;
    this.opened.set(false);
  }

  protected close(): void {
    if (!this.store.withdrawing()) this.opened.set(false);
  }

  protected escape(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    this.close();
  }

  /** A card that was redrawn (narrow, then wide again) no longer holds the opener. */
  protected finishClose(): void {
    const back = !this.done && this.opener?.isConnected ? this.opener : null;
    back?.focus();
    this.dismissed.emit(back === null);
  }
}
