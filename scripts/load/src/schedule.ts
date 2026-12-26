// Open-loop (constant arrival rate) sending: every send time is fixed up front, a slow answer
// never moves a later send, and latency is counted from the planned time.
import type { Clock } from './runtime.js';

/**
 * Merges the producers' queues so each is spread evenly over the window, in proportion to its
 * length, keeping every producer's own order.
 */
export function interleave<T>(queues: readonly (readonly T[])[]): T[] {
  return queues
    .flatMap((queue, lane) =>
      queue.map((item, index) => ({ item, at: (index + 0.5) / queue.length, lane })),
    )
    .sort((a, b) => a.at - b.at || a.lane - b.lane)
    .map((entry) => entry.item);
}

/** When send `index` of `count` is due, in milliseconds after the window starts. */
export function plannedOffset(index: number, count: number, windowMs: number): number {
  return (index * windowMs) / count;
}

/** Starts each item at its planned time without waiting for the earlier ones. */
export async function runOpenLoop<T, R>(
  items: readonly T[],
  windowMs: number,
  clock: Clock,
  send: (item: T, plannedOffsetMs: number, plannedAt: number) => Promise<R>,
): Promise<{ startedAt: number; results: R[] }> {
  const startedAt = clock.now();
  const inFlight: Promise<R>[] = [];
  for (const [index, item] of items.entries()) {
    const offset = plannedOffset(index, items.length, windowMs);
    const wait = startedAt + offset - clock.now();
    if (wait > 0) {
      await clock.sleep(wait);
    }
    inFlight.push(send(item, offset, startedAt + offset));
  }
  return { startedAt, results: await Promise.all(inFlight) };
}
