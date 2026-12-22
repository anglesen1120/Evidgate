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
import { TrackerConnectionsStore } from './tracker-connections.store';
import { TRACKER_DISCONNECT_COPY } from './tracker-page.copy';
import { TRACKER_PROVIDER_NAMES } from './tracker-work.copy';

@Component({
  selector: 'app-tracker-disconnect-dialog',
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
        @if (store.disconnectFailure(); as failure) {
          @if (failure.kind === 'throttled') {
            <app-retry-after
              [kind]="'rate_limited'"
              [retryAfterSeconds]="failure.retryAfterSeconds"
              [retryEligible]="store.disconnectRetryReady()"
              [busy]="store.disconnecting()"
              (retry)="retry()"
            />
          } @else {
            <app-inline-feedback
              data-tracker-dialog-error
              [tone]="'destructive'"
              [title]="failedText()"
            />
          }
        }
        <footer hlmDialogFooter class="mt-3">
          <button
            hlmBtn
            type="button"
            data-tracker-cancel
            [variant]="'outline'"
            class="max-md:min-h-(--eg-control-touch)"
            [attr.aria-disabled]="store.disconnecting()"
            (click)="close()"
          >
            {{ copy.cancel }}
          </button>
          <button
            #confirmButton
            hlmBtn
            type="button"
            data-tracker-confirm
            [variant]="'destructive'"
            class="max-md:min-h-(--eg-control-touch)"
            [attr.aria-disabled]="
              store.disconnecting() || !store.disconnectRetryReady() || !viewport.canMutate()
            "
            (click)="submit()"
          >
            {{ store.disconnecting() ? copy.busy : copy.confirm }}
          </button>
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class TrackerDisconnectDialogComponent {
  protected readonly store = inject(TrackerConnectionsStore);
  protected readonly viewport = inject(NarrowMutationPolicy);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  private readonly confirmButton = viewChild<ElementRef<HTMLButtonElement>>('confirmButton');

  readonly provider = input.required<TrackerProviderId>();
  /** True when the connection is gone, so the caller moves focus to the card. */
  readonly dismissed = output<boolean>();

  protected readonly copy = TRACKER_DISCONNECT_COPY;
  private readonly name = computed(() => TRACKER_PROVIDER_NAMES[this.provider()]);
  protected readonly title = computed(() => this.copy.title(this.name()));
  protected readonly body = computed(() => this.copy.body(this.name()));
  protected readonly failedText = computed(() => this.copy.failed(this.name()));
  protected readonly opened = signal(true);
  private done = false;
  private readonly opener =
    this.document.activeElement instanceof HTMLElement ? this.document.activeElement : null;

  /** The retry panel unmounts while the retry runs; the Disconnect button stays, so focus moves there. */
  protected retry(): void {
    this.confirmButton()?.nativeElement.focus();
    void this.submit();
  }

  protected async submit(): Promise<void> {
    if (!this.opened() || !(await this.store.confirmDisconnect())) return;
    if (this.destroyRef.destroyed) return;
    this.done = true;
    this.opened.set(false);
  }

  protected close(): void {
    if (!this.store.disconnecting()) this.opened.set(false);
  }

  protected escape(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    this.close();
  }

  protected finishClose(): void {
    if (!this.done && this.opener?.isConnected) this.opener.focus();
    this.dismissed.emit(this.done);
  }
}
