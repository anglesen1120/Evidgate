// The command line runtime: an argument array, no shell, a closed environment, bounded output, and
// a command that cannot start or is ended reports -1 instead of rejecting.
import { describe, expect, it } from 'vitest';

import { commandLineRuntime, runtimeEnvironment } from './runtime.js';

const node = process.execPath;

function runtimeWith(env: NodeJS.ProcessEnv = {}) {
  return commandLineRuntime('docker', env, node);
}

describe('commandLineRuntime process group', () => {
  it('commandLineRuntime_Command_LeadsItsOwnProcessGroup', async () => {
    // Signalling `-pid` works only for a group leader.
    const script = 'try { process.kill(-process.pid, 0); process.stdout.write("leader") } catch {}';
    expect((await runtimeWith().run(['-e', script])).stdout).toBe('leader');
  });
});

describe('runtimeEnvironment', () => {
  it('runtimeEnvironment_AgentEnvironment_PassesOnlyTheDockerVariables', () => {
    expect(
      runtimeEnvironment({
        PATH: '/usr/bin',
        HOME: '/home/agent',
        DOCKER_HOST: 'unix:///var/run/docker.sock',
        DOCKER_CONFIG: '/cfg',
        DOCKER_CONTEXT: 'default',
        DOCKER_CERT_PATH: '/certs',
        DOCKER_TLS_VERIFY: '1',
        XDG_RUNTIME_DIR: '/run/user/1000',
        AWS_SECRET_ACCESS_KEY: 'never',
        CANARY_AGENT: 'never',
      }),
    ).toEqual({
      PATH: '/usr/bin',
      HOME: '/home/agent',
      DOCKER_HOST: 'unix:///var/run/docker.sock',
      DOCKER_CONFIG: '/cfg',
      DOCKER_CONTEXT: 'default',
      DOCKER_CERT_PATH: '/certs',
      DOCKER_TLS_VERIFY: '1',
      XDG_RUNTIME_DIR: '/run/user/1000',
    });
  });

  it('runtimeEnvironment_UnsetVariables_AreAbsent', () => {
    expect(runtimeEnvironment({ PATH: '/usr/bin', DOCKER_HOST: undefined })).toEqual({
      PATH: '/usr/bin',
    });
  });
});

describe('commandLineRuntime', () => {
  it('commandLineRuntime_ChildWritesStdout_ReturnsStdoutAndExitCode', async () => {
    const script = 'process.stdout.write(process.argv.slice(1).join("|")); process.exit(4)';
    const result = await runtimeWith().run(['-e', script, 'a b', 'c;d']);
    expect(result).toEqual({ code: 4, stdout: 'a b|c;d' });
  });

  it('commandLineRuntime_InputGiven_ReachesTheChildStdin', async () => {
    const script = 'process.stdin.pipe(process.stdout)';
    const result = await runtimeWith().run(['-e', script], { input: 'line one\n' });
    expect(result).toEqual({ code: 0, stdout: 'line one\n' });
  });

  it('commandLineRuntime_InputIgnoredByChild_StillReturnsTheChildCode', async () => {
    const result = await runtimeWith().run(['-e', 'process.exit(3)'], { input: 'x'.repeat(1024) });
    expect(result.code).toBe(3);
  });

  it('commandLineRuntime_DiscardOutput_KeepsNoStdout', async () => {
    const result = await runtimeWith().run(['-e', 'process.stdout.write("secret")'], {
      discardOutput: true,
    });
    expect(result).toEqual({ code: 0, stdout: '' });
  });

  it('commandLineRuntime_LargeOutput_IsCutAtTheLimit', async () => {
    const script = 'process.stdout.write("x".repeat(300 * 1024))';
    const result = await runtimeWith().run(['-e', script]);
    expect(result.stdout.length).toBe(256 * 1024);
  });

  it('commandLineRuntime_BinaryMissing_ResolvesWithMinusOne', async () => {
    const runtime = commandLineRuntime('docker', { PATH: '/nonexistent' }, '/nonexistent/docker');
    await expect(runtime.run(['version'])).resolves.toEqual({ code: -1, stdout: '' });
  });

  it('commandLineRuntime_SignalAlreadyAborted_ReturnsMinusOneWithoutRunning', async () => {
    const controller = new AbortController();
    controller.abort();
    const result = await runtimeWith().run(['-e', 'process.stdout.write("ran")'], {
      signal: controller.signal,
    });
    expect(result).toEqual({ code: -1, stdout: '' });
  });

  it('commandLineRuntime_SignalAbortedMidRun_EndsTheChildWithMinusOne', async () => {
    const controller = new AbortController();
    const running = runtimeWith().run(['-e', 'setTimeout(() => {}, 5000)'], {
      signal: controller.signal,
    });
    setTimeout(() => controller.abort(), 20);
    await expect(running).resolves.toEqual({ code: -1, stdout: '' });
  });

  it('commandLineRuntime_NeitherLimitNorSignal_EndsAtTheDefaultLimit', async () => {
    const runtime = commandLineRuntime('docker', {}, node, 200);

    const result = await runtime.run(['-e', 'setInterval(() => {}, 1000)']);

    expect(result.code).toBe(-1);
  });

  it('commandLineRuntime_TimeoutElapsed_EndsTheChildWithMinusOne', async () => {
    const result = await runtimeWith().run(['-e', 'setTimeout(() => {}, 5000)'], {
      timeoutMs: 20,
    });
    expect(result).toEqual({ code: -1, stdout: '' });
  });
});
