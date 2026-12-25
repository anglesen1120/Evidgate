// The stop signals of a process: one signal drains, the timeout aborts, a second signal aborts.
import { EventEmitter } from 'node:events';

import { describe, expect, it } from 'vitest';

import { createFakeClock } from './fakeClock.testing.js';
import { stopSignals } from './signals.js';

async function settle(): Promise<void> {
  await Promise.resolve();
  await Promise.resolve();
}

describe('stopSignals', () => {
  it('first signal drains and the timeout aborts', async () => {
    const clock = createFakeClock();
    const host = new EventEmitter();
    const signals = stopSignals(host, 1_200, clock);
    host.emit('SIGINT');
    expect(signals.stop.aborted).toBe(true);
    expect(signals.abort.aborted).toBe(false);
    expect(clock.sleeps).toEqual([1_200]);
    clock.jump(1_199);
    await settle();
    expect(signals.abort.aborted).toBe(false);
    clock.jump(1);
    await settle();
    expect(signals.abort.aborted).toBe(true);
    expect(host.listenerCount('SIGINT')).toBe(0);
    expect(host.listenerCount('SIGTERM')).toBe(0);
    signals.dispose();
    clock.dispose();
  });

  it('second signal aborts at once and stops listening', async () => {
    const clock = createFakeClock();
    const host = new EventEmitter();
    const signals = stopSignals(host, 600_000, clock);
    host.emit('SIGTERM');
    host.emit('SIGTERM');
    expect(signals.abort.aborted).toBe(true);
    expect(host.listenerCount('SIGTERM')).toBe(0);
    clock.jump(600_000);
    await settle();
    expect(signals.abort.aborted).toBe(true);
    signals.dispose();
    clock.dispose();
  });

  it('dispose cancels the timer and removes the listeners', async () => {
    const clock = createFakeClock();
    const host = new EventEmitter();
    const signals = stopSignals(host, 600_000, clock);
    host.emit('SIGTERM');
    signals.dispose();
    expect(clock.pending()).toBe(0);
    clock.jump(10_000_000);
    await settle();
    expect(signals.abort.aborted).toBe(false);
    expect(host.listenerCount('SIGINT')).toBe(0);
    clock.dispose();
  });
});
