import { DOCUMENT } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  ElementRef,
  inject,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { InlineFeedbackComponent } from '../../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../../shared/ui/states/request-state.component';
import { CancelRunDialogComponent } from './cancel-run-dialog.component';
import { isTerminalRun } from './cancel-run-state';
import { CANCEL_RUN_COPY } from './cancel-run.copy';
import { CancelRunStore } from './cancel-run.store';

@Component({
  selector: 'app-cancel-run-action',
  imports: [HlmButton, InlineFeedbackComponent, RequestStateComponent, CancelRunDialogComponent],
  providers: [CancelRunStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 max-w-prose justify-items-start gap-(--eg-space-3)' },
  template: `
    @if (!terminal()) {
      <button
        hlmBtn
        type="button"
        [variant]="'outline'"
        data-run-cancel-trigger
        class="min-h-(--eg-control-touch)"
        [disabled]="denied()"
        [attr.aria-disabled]="!denied() && !store.canCancel() ? 'true' : null"
        [attr.aria-describedby]="
          disabledReason()
            ? 'run-cancel-disabled-reason'
            : !store.opened() && announcement()
              ? 'run-cancel-status'
              : null
        "
        (click)="store.open()"
      >
        {{ copy.action }}
      </button>
    }
    @if (disabledReason(); as reason) {
      <p id="run-cancel-disabled-reason" tabindex="-1" class="m-0 text-muted-foreground">
        {{ reason }}
      </p>
    }
    @if (!store.opened() && announcement(); as announcement) {
      <app-inline-feedback
        tabindex="-1"
        id="run-cancel-status"
        [title]="announcement"
        data-run-cancel-status
        [actionLabel]="store.phase() === 'waiting' ? copy.check : undefined"
        (action)="store.checkState()"
      />
      @if (store.phase() === 'poll-error') {
        <app-request-state
          [status]="'error'"
          [error]="store.error()"
          [retryEligible]="store.retryReady()"
          (retry)="store.checkState()"
        />
      }
    }
    @if (store.opened()) {
      <app-cancel-run-dialog />
    }
  `,
})
export class CancelRunActionComponent {
  protected readonly store = inject(CancelRunStore);
  private readonly document = inject(DOCUMENT);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  protected readonly copy = CANCEL_RUN_COPY;
  private focusBefore: Element | null = null;

  constructor() {
    // Captured before the render that may remove the trigger or the dialog, while focus is there.
    effect(() => {
      this.store.opened();
      this.terminal();
      this.focusBefore = this.document.activeElement;
    });
    // Focus lost with a removed control falls to <body>; the status is the stable target.
    // A connected trigger is left to the dialog, which restores focus to it.
    afterRenderEffect(() => {
      this.store.opened();
      this.terminal();
      const before = this.focusBefore;
      this.focusBefore = null;
      // A captured <body> means focus was already lost, so it is not a live control.
      if (
        this.host.querySelector('[data-run-cancel-trigger]') ||
        (before !== null && before !== this.document.body && before.isConnected)
      )
        return;
      const active = this.document.activeElement;
      if (active === null || active === this.document.body)
        this.host.querySelector<HTMLElement>('[data-run-cancel-status]')?.focus();
    });
  }
  protected readonly announcement = computed(() => {
    switch (this.store.phase()) {
      case 'polling':
        return this.copy.recorded;
      case 'canceled':
        return this.copy.canceled;
      case 'terminal':
        return this.copy.completed;
      case 'waiting':
        return this.copy.waiting;
      case 'poll-error':
        return this.copy.pollError;
      default:
        return '';
    }
  });
  protected readonly terminal = computed(() => {
    const state = this.store.detail.run()?.state;
    return state !== undefined && isTerminalRun(state);
  });
  /** No permission: unavailable, so natively disabled. A pending request stays focusable. */
  protected readonly denied = computed(() => this.store.scope() === null);
  protected readonly disabledReason = computed(() => {
    if (this.denied()) return this.copy.noPermission;
    if (this.terminal()) return this.copy.terminal;
    return this.store.phase() === 'submitting' ? this.copy.submitting : '';
  });
}
