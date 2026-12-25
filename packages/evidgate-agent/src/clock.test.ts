// The system clock counts time the host was suspended: each step takes the larger of the
// monotonic and wall-clock moves, and a wall clock set back never subtracts elapsed time.
import { afterEach, describe, expect, it, vi } from 'vitest';

import { systemClock } from './clock.js';

afterEach(() => {
  vi.restoreAllMocks();
});

function stubClocks(initial: { monotonic: number; wall: number }): {
  readonly state: { monotonic: number; wall: number };
} {
  const state = { ...initial };
  vi.spyOn(performance, 'now').mockImplementation(() => state.monotonic);
  vi.spyOn(Date, 'now').mockImplementation(() => state.wall);
  return { state };
}

describe('systemClock', () => {
  it('counts a wall-clock jump when the monotonic clock did not move', () => {
    const { state } = stubClocks({ monotonic: 1000, wall: 1_800_000_000_000 });
    const clock = systemClock();

    state.wall += 60_000;
    expect(clock.elapsed()).toBe(60_000);

    expect(clock.elapsed()).toBe(60_000);
    state.monotonic += 250;
    expect(clock.elapsed()).toBe(60_250);
  });

  it('counts monotonic time when the wall clock is set back, never going backwards', () => {
    const { state } = stubClocks({ monotonic: 1000, wall: 1_800_000_000_000 });
    const clock = systemClock();

    state.wall -= 60_000;
    const first = clock.elapsed();
    expect(first).toBe(0);

    state.monotonic += 500;
    state.wall -= 60_000;
    const second = clock.elapsed();
    expect(second).toBe(500);

    state.monotonic += 125;
    expect(clock.elapsed()).toBe(625);
  });

  it('reports wall epoch milliseconds from Date.now', () => {
    const { state } = stubClocks({ monotonic: 0, wall: 1_800_000_000_123 });
    const clock = systemClock();

    expect(clock.wall()).toBe(1_800_000_000_123);
    state.wall += 10;
    expect(clock.wall()).toBe(1_800_000_000_133);
  });

  it('rejects sleep as soon as the signal aborts', async () => {
    const clock = systemClock();
    const controller = new AbortController();

    const sleeping = clock.sleep(5_000, controller.signal);
    controller.abort();

    await expect(sleeping).rejects.toMatchObject({ name: 'AbortError' });
  });

  it('rejects sleep for an already-aborted signal and resolves otherwise', async () => {
    const clock = systemClock();
    const aborted = new AbortController();
    aborted.abort();

    await expect(clock.sleep(5_000, aborted.signal)).rejects.toThrow();

    await expect(clock.sleep(10, new AbortController().signal)).resolves.toBeUndefined();
  });
});
