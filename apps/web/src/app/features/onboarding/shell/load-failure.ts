import { DestroyRef, type Signal, computed, effect, inject, untracked } from '@angular/core';

import type { ApiError } from '../../../core/http/api-error';
import { READ_CLOCK, createReadWaitWindow } from '../steps/enable-collection.read';

/** What the shell shows of a failed setup load, and whether its retry has to wait. */
export interface LoadFailureView {
  /** The answer's message, code and request id. The shell owns the one retry control. */
  readonly shown: Signal<ApiError | null>;
  /** True while the answer's `Retry-After` window is open. */
  readonly waiting: Signal<boolean>;
  /** The sentence beside the disabled retry, or `null`. */
  readonly waitText: Signal<string | null>;
}

/** Must be called in an injection context. */
export function watchLoadFailure(error: Signal<ApiError | null>): LoadFailureView {
  const now = inject(READ_CLOCK);
  const wait = createReadWaitWindow(() => now());
  inject(DestroyRef).onDestroy(() => wait.clear());
  effect(() => {
    const seconds = error()?.retryAfterSeconds ?? null;
    untracked(() => wait.start(seconds));
  });
  return {
    // `retryable: false` keeps the shared pattern from offering a second Retry beside the shell's.
    shown: computed(() => {
      const failure = error();
      return failure === null ? null : { ...failure, retryable: false };
    }),
    waiting: wait.open,
    waitText: computed(() => {
      const remaining = wait.seconds();
      return remaining === null
        ? null
        : $localize`:@@onboarding.shell.retry-wait:The server asked you to wait before loading setup again: ${remaining}:remaining: s left.`;
    }),
  };
}
