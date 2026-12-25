// The one reason a job is being stopped, and everything that can give it: the caller's abort, the
// execution time, the wall clock and a breached limit. The first one wins.
import { waitElapsed, type Clock } from '../clock.js';

import type { EngineResult, LimitName } from './types.js';

export type StopReason = Exclude<EngineResult, { kind: 'finished' }>;

export class JobStop {
  readonly #controller = new AbortController();
  readonly #done = new AbortController();
  #reason: StopReason | undefined;

  constructor(
    private readonly clock: Clock,
    caller: AbortSignal,
  ) {
    const onAbort = (): void => {
      this.stop({ kind: 'aborted' });
    };
    if (caller.aborted) {
      onAbort();
    } else {
      caller.addEventListener('abort', onAbort, { once: true, signal: this.#done.signal });
    }
  }

  /** Aborts when the job has to stop. */
  get signal(): AbortSignal {
    return this.#controller.signal;
  }

  get reason(): StopReason | undefined {
    return this.#reason;
  }

  breach(limit: LimitName): void {
    this.stop({ kind: 'limit', limit });
  }

  /** Breaches `limit` after `ms`, unless `until` or the job's end comes first. */
  after(ms: number, limit: LimitName, until?: AbortSignal): void {
    const signal = AbortSignal.any(
      until === undefined ? [this.#done.signal] : [this.#done.signal, until],
    );
    waitElapsed(this.clock, ms, signal).then(
      () => {
        this.breach(limit);
      },
      () => undefined,
    );
  }

  stop(reason: StopReason): void {
    if (this.#reason === undefined) {
      this.#reason = reason;
      this.#controller.abort();
    }
  }

  /** Ends the timers; the reason stays. */
  close(): void {
    this.#done.abort();
  }
}
