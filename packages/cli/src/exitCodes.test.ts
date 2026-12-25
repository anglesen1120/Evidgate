// `ExitCode` is the closed registry; only the branded `ChildExitCode` carries an arbitrary
// status, and only `runs exec` makes one.
import { describe, expect, it } from 'vitest';

import { childExitCode, ExitCode, type ProcessExitCode } from './exitCodes.js';

describe('exit codes', () => {
  it('ExitCodes_ChildPassthrough_IsBrandedSeparatelyFromTheClosedUnion', () => {
    const child: ProcessExitCode = childExitCode(7);
    expect(child).toBe(7);

    // @ts-expect-error a plain number is not a registered ExitCode
    const unregistered: ExitCode = 7;
    expect(unregistered).toBe(7);
    expect(Object.values(ExitCode)).toEqual([0, 1, 2, 3, 4, 5]);
  });
});
