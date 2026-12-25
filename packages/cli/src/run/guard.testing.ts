// Deterministic timer seams and process probes the shard-stop specs share. The fake schedule
// only drives the guard (watchdog + poll + request timeouts); real children and real network
// traffic still run on the real clock, one turn at a time.
//
// This file is not a spec: the shared Vitest base collects `src/**/*.test.ts` only, and
// tsconfig.json excludes it from the emitting project.
import { spawnSync } from 'node:child_process';

/** Resolves after the microtask queue and one real macrotask turn have run. */
export async function flushTurn(): Promise<void> {
  await Promise.resolve();
  await new Promise<void>((resolve) => setImmediate(resolve));
}

/**
 * A manually advanced monotonic clock and timer queue. `advance` fires due timers in deadline
 * (then insertion) order and lets the awaiting promises settle between timers, so a guard
 * polling loop can be driven through many polls without waiting.
 */
export class FakeSchedule {
  private current = 0;
  private nextId = 1;
  private readonly timers = new Map<number, { readonly at: number; readonly fn: () => void }>();

  readonly now = (): number => this.current;

  readonly setTimer = (fn: () => void, ms: number): unknown => {
    const id = this.nextId++;
    this.timers.set(id, { at: this.current + Math.max(0, ms), fn });
    return id;
  };

  readonly clearTimer = (handle: unknown): void => {
    this.timers.delete(handle as number);
  };

  /** Number of timers still waiting (a leak check for a stopped guard). */
  pending(): number {
    return this.timers.size;
  }

  /** The earliest deadline still waiting, or `undefined` when none is scheduled. */
  nextDeadline(): number | undefined {
    let earliest: number | undefined;
    for (const timer of this.timers.values()) {
      if (earliest === undefined || timer.at < earliest) earliest = timer.at;
    }
    return earliest;
  }

  /** Fires every timer due at or before now + `ms`, flushing promises between timers. */
  async advance(ms: number): Promise<void> {
    const target = this.current + ms;
    await this.advanceTo(target);
  }

  async advanceTo(target: number): Promise<void> {
    for (;;) {
      let nextId: number | undefined;
      let next: { readonly at: number; readonly fn: () => void } | undefined;
      for (const [id, timer] of this.timers) {
        if (timer.at > target) continue;
        if (
          next === undefined ||
          timer.at < next.at ||
          (timer.at === next.at && id < (nextId ?? id))
        ) {
          nextId = id;
          next = timer;
        }
      }
      if (nextId === undefined || next === undefined) break;
      this.timers.delete(nextId);
      this.current = Math.max(this.current, next.at);
      next.fn();
      await flushTurn();
    }
    this.current = Math.max(this.current, target);
  }
}

/** True when a pid names a live (non-zombie) process; POSIX only. */
export function processAlive(pid: number): boolean {
  try {
    process.kill(pid, 0);
  } catch (error) {
    return (error as NodeJS.ErrnoException).code === 'EPERM';
  }
  // A zombie still answers kill(0); `ps` is only consulted when the signal succeeded.
  const stat = spawnSync('ps', ['-p', String(pid), '-o', 'stat='], { encoding: 'utf8' });
  if (stat.status !== 0) return false;
  return !stat.stdout.trim().startsWith('Z');
}
