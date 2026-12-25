import { setTimeout as delay } from 'node:timers/promises';

/** Time as the agent reads it. Tests drive a fake one, so no test waits for a real interval. */
export interface Clock {
  /** Milliseconds since an arbitrary start, counting time the host was suspended. */
  elapsed(): number;
  /** Epoch milliseconds, only for what the server compares with its own clock. */
  wall(): number;
  /** Resolves after `ms`; rejects as soon as `signal` aborts. */
  sleep(ms: number, signal: AbortSignal): Promise<void>;
  /** A uniform sample in `[0, 1)`. */
  random(): number;
}

export function systemClock(): Clock {
  let monotonic = performance.now();
  let wall = Date.now();
  let total = 0;
  return {
    // The monotonic clock stops while a host sleeps and the wall clock does not, so each step counts
    // the larger of the two. A wall clock moved forward only ends a lease early; moved back, it is ignored.
    elapsed() {
      const nextMonotonic = performance.now();
      const nextWall = Date.now();
      total += Math.max(nextMonotonic - monotonic, nextWall - wall, 0);
      monotonic = nextMonotonic;
      wall = nextWall;
      return total;
    },
    wall: () => Date.now(),
    sleep: (ms, signal) => delay(Math.max(ms, 0), undefined, { signal }),
    random: () => Math.random(),
  };
}
