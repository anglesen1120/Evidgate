import { afterEach, describe, expect, it, vi } from 'vitest';

import { runChild } from './childProcess.js';

import type { ChildRunOptions } from './childProcess.js';

function options(script: string, output: string[] = []): ChildRunOptions {
  return {
    args: ['-e', script],
    cwd: process.cwd(),
    env: {},
    output: (text) => void output.push(text),
    errorOutput: () => undefined,
  };
}

describe('runChild', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('RunChild_GroupKillAnswersEperm_ReturnsTheExitCode', async () => {
    const kill = process.kill.bind(process);
    const spy = vi.spyOn(process, 'kill').mockImplementation((pid, signal) => {
      if (pid < 0) throw Object.assign(new Error('not permitted'), { code: 'EPERM' });
      return kill(pid, signal);
    });

    const result = await runChild(options('process.exit(7)'));

    expect(result.code).toBe(7);
    expect(spy).toHaveBeenCalled();
  });

  it('RunChild_DetachedProcessHoldsThePipes_ReturnsAfterTheWait', async () => {
    const output: string[] = [];
    const script = `
      const { spawn } = require('node:child_process');
      const other = spawn(process.execPath, ['-e', 'setInterval(() => {}, 1000)'], {
        detached: true,
        stdio: ['ignore', 'inherit', 'inherit'],
      });
      other.unref();
      process.stdout.write(String(other.pid));
    `;

    const result = await runChild({ ...options(script, output), pipeWaitMs: 200 });
    // Still alive: nothing but the wait ended the run. Killing it is the positive control.
    const alive = process.kill(Number(output.join('')), 'SIGKILL');

    expect(result.code).toBe(0);
    expect(alive).toBe(true);
  });
});
