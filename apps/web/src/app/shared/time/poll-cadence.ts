// The wait between reads of something a server is still working on: fast at first, slower after
// 30 s, and no more after 15 minutes. A hidden tab holds the wait and resumes it on return.

import { clampTimerDelay } from './timer-delay';

export const POLL_FAST_MS = 2_000;
export const POLL_SLOW_MS = 10_000;
export const POLL_SLOW_AFTER_MS = 30_000;
export const POLL_STOP_AFTER_MS = 15 * 60_000;

export interface PollCadenceHooks {
  /** Reads once; the reader asks for the next wait when the read settles. */
  readonly poll: () => void;
  /** The tab was hidden: drop what is in flight. */
  readonly suspend?: () => void;
  /** Whether a tab that becomes visible should resume reading. */
  readonly wanted: () => boolean;
}

export class PollCadence {
  private timer: ReturnType<typeof setTimeout> | undefined;
  private startedAt = 0;
  private nextDueAt: number | null = null;
  private listening = false;

  constructor(
    private readonly document: Document,
    private readonly hooks: PollCadenceHooks,
  ) {}

  listen(): void {
    if (this.listening) return;
    this.listening = true;
    this.document.addEventListener('visibilitychange', this.onVisibility);
  }

  unlisten(): void {
    if (!this.listening) return;
    this.listening = false;
    this.document.removeEventListener('visibilitychange', this.onVisibility);
  }

  /** A fresh wait: the whole window ahead and nothing scheduled. */
  start(): void {
    this.cancel();
    this.restartWindow();
  }

  /** Gives the reader another full window, for a user who asked to check again. */
  restartWindow(): void {
    this.startedAt = Date.now();
  }

  /**
   * Schedules the next read at least `minimumMs` from now. False when it would fall outside the
   * window: nothing is scheduled then and the reader has to say it stopped.
   */
  scheduleNext(minimumMs: number): boolean {
    const elapsed = Date.now() - this.startedAt;
    const interval = elapsed < POLL_SLOW_AFTER_MS ? POLL_FAST_MS : POLL_SLOW_MS;
    const delay = clampTimerDelay(Math.max(interval, minimumMs));
    if (elapsed + delay > POLL_STOP_AFTER_MS) {
      this.cancel();
      return false;
    }
    this.arm(delay);
    return true;
  }

  /** Drops the timer but keeps when the read was due. */
  pause(): void {
    clearTimeout(this.timer);
    this.timer = undefined;
  }

  cancel(): void {
    this.pause();
    this.nextDueAt = null;
  }

  private arm(delayMs: number): void {
    this.pause();
    const delay = Math.max(0, clampTimerDelay(delayMs));
    this.nextDueAt = Date.now() + delay;
    this.timer = setTimeout(() => this.hooks.poll(), delay);
  }

  private readonly onVisibility = (): void => {
    if (this.document.hidden) {
      this.pause();
      this.hooks.suspend?.();
      return;
    }
    if (!this.hooks.wanted()) return;
    const due = this.nextDueAt;
    if (due !== null && due > Date.now()) this.arm(due - Date.now());
    else this.hooks.poll();
  };
}
