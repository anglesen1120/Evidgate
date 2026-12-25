// The `run` command: configuration, sandbox preflight, one signal drain and closing the sandbox.
import { EventEmitter } from 'node:events';
import { join } from 'node:path';

import { CliError } from '@evidgate/cli/shared';
import { describe, expect, it } from 'vitest';

import {
  configYaml,
  useAgentDouble,
  validJobSpec,
  type AgentDouble,
} from './agentFixture.testing.js';
import { run } from './run.js';
import type { Sandbox } from './sandbox/start.js';

const sandboxSection = [
  'sandbox:',
  '  runtime: docker',
  '  workspace_root: /tmp/evidgate-ws',
  'engines:',
  '  playwright:',
  '    image: mcr.microsoft.com/playwright',
].join('\n');

describe('run', () => {
  const world: AgentDouble = useAgentDouble();

  function outputs(): {
    readonly stdout: string[];
    readonly stderr: string[];
    readonly stdoutWrite: (text: string) => void;
    readonly stderrWrite: (text: string) => void;
  } {
    const stdout: string[] = [];
    const stderr: string[] = [];
    return {
      stdout,
      stderr,
      stdoutWrite: (text) => stdout.push(text),
      stderrWrite: (text) => stderr.push(text),
    };
  }

  async function configFile(sandbox: boolean): Promise<string> {
    const base = configYaml({ apiUrl: world.api.url, keyFile: await world.keyFile() });
    return world.scratch.write('run.yaml', sandbox ? `${base}\n${sandboxSection}\n` : base);
  }

  it('run_ConfigWithoutSandbox_RefusesBeforeStartingAnything', async () => {
    const out = outputs();
    const configPath = await configFile(false);
    let started = false;
    const code = await run({
      configPath,
      env: {},
      stdout: out.stdoutWrite,
      stderr: out.stderrWrite,
      openSandbox: () => {
        started = true;
        return Promise.reject(new Error('must not start'));
      },
    });
    expect(code).toBe(3);
    expect(started).toBe(false);
    expect(out.stderr.join('')).toContain('invalid_config');
    expect(world.api.tokens()).toHaveLength(0);
  });

  it('run_SandboxPreflightRefuses_ReportsTheRefusalAndSignsInToNothing', async () => {
    const out = outputs();
    const configPath = await configFile(true);
    const code = await run({
      configPath,
      env: {},
      stdout: out.stdoutWrite,
      stderr: out.stderrWrite,
      openSandbox: () =>
        Promise.reject(
          new CliError('the host has no container runtime', { code: 'sandbox_unfit' }),
        ),
    });
    expect(code).toBe(3);
    expect(out.stderr.join('')).toContain('sandbox_unfit');
    expect(world.api.tokens()).toHaveLength(0);
  });

  it('run_OneSignal_DrainsTheJob,ClosesTheSandboxAndExitsZero', async () => {
    const out = outputs();
    const configPath = await configFile(true);
    const signals = new EventEmitter();
    let closed = 0;
    let seen: unknown;
    const sandbox: Sandbox = {
      directories: (id) =>
        Promise.resolve({
          jobId: id,
          spoolDirectory: join(world.scratch.path(), 'spool', id),
          outboundDirectory: join(world.scratch.path(), 'outbound', id),
          release: () => Promise.resolve(),
        }),
      run: () => {
        signals.emit('SIGTERM');
        return Promise.resolve({ kind: 'aborted' });
      },
      close: () => {
        closed += 1;
        return Promise.resolve();
      },
    };
    world.api.enqueue(validJobSpec());
    const code = await run({
      configPath,
      env: {},
      stdout: out.stdoutWrite,
      stderr: out.stderrWrite,
      signals,
      clock: world.clock,
      fetch: world.api.fetch,
      openSandbox: (options) => {
        seen = options;
        return Promise.resolve(sandbox);
      },
    });
    expect(code).toBe(0);
    expect(closed).toBe(1);
    expect(seen).toMatchObject({
      agentId: '0192f0c1-0000-7000-8000-0000000000a1',
      facts: { platform: process.platform },
    });
    expect(world.api.claims()).toHaveLength(1);
    expect(signals.listenerCount('SIGTERM')).toBe(0);
  });
});
