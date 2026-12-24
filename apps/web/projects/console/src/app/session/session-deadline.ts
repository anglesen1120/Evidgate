// Watches both deadlines while protected screens are shown: a warning before the idle one, and the
// end of the session at whichever comes first. The server still decides; this only clears the screen.

import { DOCUMENT } from '@angular/common';
import { effect, inject, Injectable, signal, untracked } from '@angular/core';
import { clampTimerDelay } from '@web/shared/time/timer-delay';

import { SessionStore } from './session.store';

export const WARNING_MS = 120_000;

@Injectable()
export class SessionDeadline {
  private readonly session = inject(SessionStore);
  private readonly document = inject(DOCUMENT);
  private readonly warn = signal(false);
  readonly warning = this.warn.asReadonly();
  /** The idle deadline already warned about, so a dismissed warning stays dismissed. */
  private warned: string | null = null;

  constructor() {
    effect((onCleanup) => {
      const state = this.session.state();
      if (state.status !== 'signed-in') {
        this.warn.set(false);
        return;
      }
      const { idleExpiresAt, absoluteExpiresAt } = state.session;
      const left = () =>
        Math.min(this.session.msUntil(idleExpiresAt), this.session.msUntil(absoluteExpiresAt));
      // A timer can fire before the wall clock reaches the deadline, and a sleeping machine delays
      // it, so each firing and each return to the tab arms it again for what is left.
      let ending: ReturnType<typeof setTimeout> | undefined;
      const end = () => {
        clearTimeout(ending);
        const rest = left();
        if (rest <= 0) this.session.lost();
        else ending = setTimeout(end, clampTimerDelay(rest));
      };
      if (left() <= 0) {
        untracked(end);
        return;
      }
      untracked(end);
      const timers: ReturnType<typeof setTimeout>[] = [];
      if (this.warned !== idleExpiresAt) {
        this.warn.set(false);
        const lead = this.session.msUntil(idleExpiresAt) - WARNING_MS;
        const raise = () => {
          this.warned = idleExpiresAt;
          this.warn.set(true);
        };
        timers.push(setTimeout(raise, clampTimerDelay(Math.max(0, lead))));
      }
      this.document.addEventListener('visibilitychange', end);
      onCleanup(() => {
        clearTimeout(ending);
        timers.forEach(clearTimeout);
        this.document.removeEventListener('visibilitychange', end);
      });
    });
  }

  dismiss(): void {
    this.warn.set(false);
  }
}
