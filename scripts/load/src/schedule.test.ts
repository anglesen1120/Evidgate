import { describe, expect, it } from 'vitest';

import { interleave, runOpenLoop } from './schedule.js';

describe('runOpenLoop', () => {
  it('counts from the planned time when the sender itself is late', async () => {
    let now = 1000;
    // Every timer fires 40 ms late.
    const clock = {
      now: () => now,
      sleep: (milliseconds: number) => {
        now += milliseconds + 40;
        return Promise.resolve();
      },
    };

    const { results } = await runOpenLoop(['a', 'b', 'c'], 300, clock, (_item, offset, at) =>
      Promise.resolve({ offset, late: now - at }),
    );

    expect(results).toEqual([
      { offset: 0, late: 0 },
      { offset: 100, late: 40 },
      { offset: 200, late: 40 },
    ]);
  });
});

describe('interleave', () => {
  it('spreads each queue over the whole sequence and keeps its order', () => {
    expect(
      interleave([
        ['a1', 'a2', 'a3', 'a4'],
        ['b1', 'b2'],
      ]),
    ).toEqual(['a1', 'b1', 'a2', 'a3', 'b2', 'a4']);
  });
});
