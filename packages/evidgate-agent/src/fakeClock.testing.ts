// A virtual clock for the specs. Time moves only when every sleeper is waiting and no request is in
// flight, so a spec sees the same order of events on every run and no spec waits for a real interval.
import type { Clock } from './clock.js';

/** A rejection reason that is always an Error, as Promise rejections should be. */
function asError(reason: unknown): Error {
  return reason instanceof Error ? reason : new Error(String(reason));
}

export interface FakeClock extends Clock {
  /** Every duration the agent asked to sleep, in the order it asked. */
  readonly sleeps: number[];
  /** Sleepers waiting now. */
  pending(): number;
  /** Time passing at once: elapsed and wall time move together, then every due sleeper wakes. */
  jump(ms: number): void;
  /**
   * The host was suspended: elapsed and wall time move on, but a timer stood still and keeps the
   * whole of what it had left to wait.
   */
  suspend(ms: number): void;
  /** Samples `random()` returns first; afterwards `fallbackRandom`. */
  queueRandom(...values: number[]): void;
  /** What `random()` answers when no sample is queued. */
  setFallbackRandom(value: number): void;
  /** While it answers true time stands still. The double sets it to "a request is in flight". */
  setBusy(probe: () => boolean): void;
  /** Stops moving time; a spec that ends with a sleeper left behind calls it. */
  dispose(): void;
}

/** The virtual wall clock starts here. */
export const fakeWallStart = Date.UTC(2031, 5, 1, 12, 0, 0);

const settleMs = 3;
const elapsedStart = 5_000;

interface Sleeper {
  due: number;
  readonly wake: () => void;
}

/** The sleepers and the real timer that wakes them once no request is in flight. */
class Timeline {
  now = elapsedStart;
  busy: () => boolean = () => false;
  sleepers: Sleeper[] = [];
  timer: ReturnType<typeof setTimeout> | undefined;
  disposed = false;

  advanceTo(time: number): void {
    this.now = Math.max(this.now, time);
    const due = this.sleepers.filter((sleeper) => sleeper.due <= this.now);
    this.sleepers = this.sleepers.filter((sleeper) => sleeper.due > this.now);
    due.forEach((sleeper) => sleeper.wake());
  }

  add(sleeper: Sleeper): void {
    this.sleepers.push(sleeper);
    this.schedule();
  }

  suspend(ms: number): void {
    this.now += ms;
    this.sleepers.forEach((sleeper) => {
      sleeper.due += ms;
    });
  }

  remove(sleeper: Sleeper): void {
    this.sleepers = this.sleepers.filter((other) => other !== sleeper);
  }

  schedule(): void {
    if (this.timer !== undefined || this.disposed || this.sleepers.length === 0) {
      return;
    }
    this.timer = setTimeout(() => {
      this.timer = undefined;
      if (this.busy() || this.sleepers.length === 0) {
        this.schedule();
        return;
      }
      this.advanceTo(Math.min(...this.sleepers.map((sleeper) => sleeper.due)));
      this.schedule();
    }, settleMs);
  }

  dispose(): void {
    this.disposed = true;
    if (this.timer !== undefined) {
      clearTimeout(this.timer);
      this.timer = undefined;
    }
  }
}

export function createFakeClock(): FakeClock {
  const timeline = new Timeline();
  const queued: number[] = [];
  const sleeps: number[] = [];
  let fallbackRandom = 0.5;

  function sleep(ms: number, signal: AbortSignal): Promise<void> {
    sleeps.push(ms);
    if (signal.aborted) {
      return Promise.reject(asError(signal.reason));
    }
    return new Promise<void>((resolve, reject) => {
      const sleeper: Sleeper = {
        due: timeline.now + Math.max(ms, 0),
        wake: () => {
          signal.removeEventListener('abort', onAbort);
          resolve();
        },
      };
      function onAbort(): void {
        timeline.remove(sleeper);
        reject(asError(signal.reason));
      }
      signal.addEventListener('abort', onAbort, { once: true });
      timeline.add(sleeper);
    });
  }

  return {
    sleeps,
    elapsed: () => timeline.now,
    wall: () => fakeWallStart + (timeline.now - elapsedStart),
    random: () => queued.shift() ?? fallbackRandom,
    pending: () => timeline.sleepers.length,
    sleep,
    jump: (ms) => {
      timeline.advanceTo(timeline.now + ms);
      timeline.schedule();
    },
    suspend: (ms) => {
      timeline.suspend(ms);
      timeline.schedule();
    },
    queueRandom: (...values) => {
      queued.push(...values);
    },
    setFallbackRandom: (value) => {
      fallbackRandom = value;
    },
    setBusy: (probe) => {
      timeline.busy = probe;
    },
    dispose: () => timeline.dispose(),
  };
}
