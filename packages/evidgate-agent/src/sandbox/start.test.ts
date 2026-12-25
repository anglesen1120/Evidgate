// What a host must offer before the sandbox starts, and the workspace a job runs in.
import { mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { CliError } from '@evidgate/cli/shared';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { systemClock } from '../clock.js';
import type { JobPlan } from '../jobspec.js';
import { SecretValue } from '../secrets.js';
import { useScratchDirectory, type ScratchDirectory } from '../scratchDirectory.testing.js';

import type { Answer, RecordingRuntime } from './recordingRuntime.testing.js';
import { createRecordingRuntime } from './recordingRuntime.testing.js';
import type * as ReporterMounts from './reporterMounts.js';
import { reporterModules } from './reporterMounts.js';
import {
  preflightSandbox,
  runInWorkspace,
  startSandbox,
  type HostFacts,
  type Sandbox,
  type SandboxJob,
} from './start.js';
import { sandboxConfig, jobId, jobPlan, refusalOf } from './engineFixture.testing.js';
import type { EngineRunner } from './types.js';
import type { Workspaces } from './workspace.js';

// A build without the reporter beside the agent, which cannot be arranged on disk.
const broken = vi.hoisted(() => ({ reporter: false }));
vi.mock('./reporterMounts.js', async (original) => {
  const real = await original<typeof ReporterMounts>();
  return {
    ...real,
    reporterMounts: () =>
      broken.reporter ? Promise.reject(new Error('not found')) : real.reporterMounts(),
  };
});

const realUid = typeof process.getuid === 'function' ? process.getuid() : 1000;
const realGid = typeof process.getgid === 'function' ? process.getgid() : 1000;

function daemonAnswer(
  overrides: { version?: string; cgroup?: string; context?: string } = {},
): Answer {
  return (args) => {
    if (args[0] === 'version') {
      return { code: 0, stdout: `${overrides.version ?? '28.0.0'}\n` };
    }
    if (args[0] === 'info') {
      return { code: 0, stdout: `${overrides.cgroup ?? '2'}\n` };
    }
    if (args[0] === 'context') {
      return { code: 0, stdout: `${overrides.context ?? 'unix:///var/run/docker.sock'}\n` };
    }
    return { code: 0, stdout: '' };
  };
}

describe('preflightSandbox', () => {
  const scratch: ScratchDirectory = useScratchDirectory();

  async function cgroupRoot(): Promise<string> {
    const root = join(scratch.path(), 'cgroup');
    await mkdir(root, { recursive: true });
    await scratch.write('cgroup/cgroup.controllers', 'cpu memory pids\n');
    return root;
  }

  function facts(overrides: Partial<HostFacts> = {}, cgroup?: string): HostFacts {
    return {
      platform: 'linux',
      uid: realUid,
      gid: realGid,
      env: {},
      ...(cgroup === undefined ? {} : { cgroupRoot: cgroup }),
      ...overrides,
    };
  }

  function runtime(overrides?: Parameters<typeof daemonAnswer>[0]): RecordingRuntime {
    return createRecordingRuntime(daemonAnswer(overrides));
  }

  it('preflightSandbox_FitHost_ReturnsUidGidAndReporterMounts', async () => {
    const cgroup = await cgroupRoot();
    const config = sandboxConfig({
      runtime: 'docker',
      workspaceRoot: join(scratch.path(), 'no-root-yet'),
    });
    const preflight = await preflightSandbox(config, facts({}, cgroup), runtime());
    expect(preflight.uid).toBe(realUid);
    expect(preflight.gid).toBe(realGid);
    expect(preflight.reporter.length).toBeGreaterThan(0);
    for (const mount of preflight.reporter) {
      expect(mount.readOnly).toBe(true);
      expect(mount.target.startsWith(`${reporterModules}/`)).toBe(true);
    }
  });

  it('preflightSandbox_NotLinux_RefusesWithoutTouchingTheRuntime', async () => {
    const rt = runtime();
    const error = await refusalOf(
      preflightSandbox(sandboxConfig(), facts({ platform: 'darwin' }, await cgroupRoot()), rt),
    );
    expect(error.code).toBe('sandbox_platform_unsupported');
    expect(rt.calls).toEqual([]);
  });

  it('preflightSandbox_MissingUidOrGid_RefusesWithoutTouchingTheRuntime', async () => {
    const rt = runtime();
    for (const overrides of [{ uid: undefined }, { gid: undefined }]) {
      const error = await refusalOf(
        preflightSandbox(sandboxConfig(), facts(overrides, await cgroupRoot()), rt),
      );
      expect(error.code).toBe('sandbox_platform_unsupported');
    }
    expect(rt.calls).toEqual([]);
  });

  it('preflightSandbox_RootUserOrGroup_RefusesWithoutTouchingTheRuntime', async () => {
    const rt = runtime();
    for (const overrides of [{ uid: 0 }, { gid: 0 }]) {
      const error = await refusalOf(
        preflightSandbox(sandboxConfig(), facts(overrides, await cgroupRoot()), rt),
      );
      expect(error.code).toBe('sandbox_root_user');
    }
    expect(rt.calls).toEqual([]);
  });

  it('preflightSandbox_PodmanRuntime_RefusesWithoutTouchingTheRuntime', async () => {
    const rt = runtime();
    const error = await refusalOf(
      preflightSandbox(sandboxConfig({ runtime: 'podman' }), facts({}, await cgroupRoot()), rt),
    );
    expect(error.code).toBe('sandbox_runtime_unproven');
    expect(rt.calls).toEqual([]);
  });

  it('preflightSandbox_CgroupControllersFileMissing_RefusesWithoutTouchingTheRuntime', async () => {
    const rt = runtime();
    const error = await refusalOf(
      preflightSandbox(sandboxConfig(), facts({}, join(scratch.path(), 'absent')), rt),
    );
    expect(error.code).toBe('sandbox_cgroup_unsupported');
    expect(rt.calls).toEqual([]);
  });

  it('preflightSandbox_DockerVersion27_RefusesAsTooOld', async () => {
    const rt = runtime({ version: '27.9.1' });
    const error = await refusalOf(
      preflightSandbox(sandboxConfig(), facts({}, await cgroupRoot()), rt),
    );
    expect(error.code).toBe('sandbox_runtime_too_old');
    expect(rt.calls).toEqual([['version', '--format', '{{.Server.Version}}']]);
  });

  it('preflightSandbox_DockerVersionUnparseable_RefusesAsTooOld', async () => {
    const error = await refusalOf(
      preflightSandbox(
        sandboxConfig(),
        facts({}, await cgroupRoot()),
        runtime({ version: 'unknown' }),
      ),
    );
    expect(error.code).toBe('sandbox_runtime_too_old');
  });

  it('preflightSandbox_DockerVersionEqualsMinimum_AcceptsIt', async () => {
    await expect(
      preflightSandbox(
        sandboxConfig({ workspaceRoot: join(scratch.path(), 'workspaces') }),
        facts({}, await cgroupRoot()),
        runtime({ version: '28' }),
      ),
    ).resolves.toMatchObject({ uid: realUid, gid: realGid });
  });

  it('preflightSandbox_DockerDoesNotAnswer_RefusesAsUnavailable', async () => {
    const rt = createRecordingRuntime(() => ({ code: 1, stdout: '' }));
    const error = await refusalOf(
      preflightSandbox(sandboxConfig(), facts({}, await cgroupRoot()), rt),
    );
    expect(error.code).toBe('sandbox_runtime_unavailable');
  });

  it('preflightSandbox_CgroupVersion1_Refuses', async () => {
    const rt = runtime({ cgroup: '1' });
    const error = await refusalOf(
      preflightSandbox(sandboxConfig(), facts({}, await cgroupRoot()), rt),
    );
    expect(error.code).toBe('sandbox_cgroup_unsupported');
    expect(rt.calls).toContainEqual(['info', '--format', '{{.CgroupVersion}}']);
  });

  it('preflightSandbox_RemoteDockerHost_RefusesWithoutAskingTheContext', async () => {
    const rt = runtime();
    const error = await refusalOf(
      preflightSandbox(
        sandboxConfig(),
        facts({ env: { DOCKER_HOST: 'tcp://10.0.0.5:2375' } }, await cgroupRoot()),
        rt,
      ),
    );
    expect(error.code).toBe('sandbox_runtime_remote');
    expect(rt.calls.some((args) => args[0] === 'context')).toBe(false);
  });

  it('preflightSandbox_RemoteDockerContext_Refuses', async () => {
    const rt = runtime({ context: 'ssh://agent@build.example.com' });
    const error = await refusalOf(
      preflightSandbox(sandboxConfig(), facts({}, await cgroupRoot()), rt),
    );
    expect(error.code).toBe('sandbox_runtime_remote');
    expect(rt.calls).toContainEqual([
      'context',
      'inspect',
      '--format',
      '{{.Endpoints.docker.Host}}',
    ]);
  });

  it('preflightSandbox_UnixDockerHostInEnv_AcceptsWithoutAskingTheContext', async () => {
    const rt = runtime();
    await expect(
      preflightSandbox(
        sandboxConfig({ workspaceRoot: join(scratch.path(), 'workspaces') }),
        facts({ env: { DOCKER_HOST: 'unix:///run/user/1000/docker.sock' } }, await cgroupRoot()),
        rt,
      ),
    ).resolves.toMatchObject({ uid: realUid });
    expect(rt.calls.some((args) => args[0] === 'context')).toBe(false);
  });
});

describe('startSandbox', () => {
  const scratch: ScratchDirectory = useScratchDirectory();

  afterEach(() => {
    broken.reporter = false;
  });

  // A stand-in `docker` on the path: it answers the preflight, and every other command with `status`.
  async function start(status: number): Promise<Sandbox> {
    const bin = join(scratch.path(), 'bin');
    await mkdir(bin);
    const script = [
      '#!/bin/sh',
      'case "$1" in',
      'version) echo 28.0.0 ;;',
      'info) echo 2 ;;',
      'context) echo unix:///var/run/docker.sock ;;',
      `*) exit ${String(status)} ;;`,
      'esac',
    ].join('\n');
    await writeFile(join(bin, 'docker'), `${script}\n`, { mode: 0o700 });
    await mkdir(join(scratch.path(), 'cgroup'));
    await scratch.write('cgroup/cgroup.controllers', 'cpu memory pids\n');
    return startSandbox({
      config: sandboxConfig({ workspaceRoot: join(scratch.path(), 'root') }),
      agentId: '0b6f9c2e-1111-4222-8333-444455556666',
      secrets: { sources: new Map(), env: {}, log: () => undefined },
      facts: {
        platform: 'linux',
        uid: realUid,
        gid: realGid,
        env: { PATH: `${bin}:${process.env['PATH'] ?? ''}` },
        cgroupRoot: join(scratch.path(), 'cgroup'),
      },
      clock: systemClock(),
      log: () => undefined,
    });
  }

  it('startSandbox_FitHost_Starts', async () => {
    const sandbox = await start(0);
    await sandbox.close();
  });

  it('startSandbox_ReporterNotInstalled_Refuses', async () => {
    broken.reporter = true;
    expect((await refusalOf(start(0))).code).toBe('sandbox_reporter');
  });

  it('startSandbox_LeftoversCannotBeRemoved_Refuses', async () => {
    expect((await refusalOf(start(1))).code).toBe('sandbox_leftovers');
  });
});

describe('runInWorkspace', () => {
  const scratch: ScratchDirectory = useScratchDirectory();
  const plan: JobPlan = jobPlan();

  function workspaces(create: Workspaces['create']): { port: Workspaces; disposed: number[] } {
    const disposed: number[] = [];
    return {
      disposed,
      port: {
        create,
        openJob: () => Promise.reject(new Error('not expected in this spec')),
        removeLeftovers: () => Promise.resolve(),
        close: () => Promise.resolve(),
      },
    };
  }

  function job(): SandboxJob {
    return {
      jobId,
      plan,
      producerId: 'shard-1',
      secrets: new Map([['secret:api.token', new SecretValue('api-secret-value-9876543210')]]),
      spoolDirectory: join(scratch.path(), 'spool'),
      signal: new AbortController().signal,
    };
  }

  it('runInWorkspace_EngineReturns_DisposesWorkspaceAndPassesTheJob', async () => {
    const dir = join(scratch.path(), 'ws');
    const seen: unknown[] = [];
    let disposed = 0;
    const port = workspaces((id) => {
      seen.push(id);
      return Promise.resolve({
        jobId: id,
        directory: dir,
        abandon: () => undefined,
        dispose: () => {
          disposed += 1;
          return Promise.resolve();
        },
      });
    });
    const engine: EngineRunner = {
      run: (input) => {
        seen.push(input);
        return Promise.resolve({ kind: 'finished', exitCode: 0 });
      },
    };
    await expect(runInWorkspace(engine, port.port, job(), () => undefined)).resolves.toEqual({
      kind: 'finished',
      exitCode: 0,
    });
    expect(disposed).toBe(1);
    expect(seen[0]).toBe(jobId);
    expect(seen[1]).toMatchObject({
      plan,
      workspace: { jobId, directory: dir },
      spoolDirectory: join(scratch.path(), 'spool'),
    });
  });

  it('runInWorkspace_EngineThrows_DisposesWorkspaceAndRethrows', async () => {
    let disposed = 0;
    const port = workspaces((id) =>
      Promise.resolve({
        jobId: id,
        directory: join(scratch.path(), 'ws'),
        abandon: () => undefined,
        dispose: () => {
          disposed += 1;
          return Promise.resolve();
        },
      }),
    );
    const engine: EngineRunner = { run: () => Promise.reject(new Error('engine broke')) };
    await expect(runInWorkspace(engine, port.port, job(), () => undefined)).rejects.toThrow(
      'engine broke',
    );
    expect(disposed).toBe(1);
  });

  it('runInWorkspace_WorkspaceCreationFails_RefusesWithoutRunningTheEngine', async () => {
    let ran = false;
    const logged: unknown[] = [];
    const port = workspaces(() =>
      Promise.reject(Object.assign(new Error('disk full'), { code: 'ENOSPC' })),
    );
    const engine: EngineRunner = {
      run: () => {
        ran = true;
        return Promise.resolve({ kind: 'finished', exitCode: 0 });
      },
    };
    await expect(
      runInWorkspace(engine, port.port, job(), (event, fields) => logged.push([event, fields])),
    ).resolves.toEqual({
      kind: 'setup_failed',
      phase: 'workspace',
      code: 'workspace_failed',
    });
    expect(ran).toBe(false);
    expect(logged).toEqual([['sandbox_setup_failed', { job_id: jobId, code: 'ENOSPC' }]]);
  });

  it('runInWorkspace_Callback_RunsAfterTheEngineAndBeforeDispose', async () => {
    const order: string[] = [];
    const port = workspaces((id) =>
      Promise.resolve({
        jobId: id,
        directory: join(scratch.path(), 'ws'),
        abandon: () => undefined,
        dispose: () => {
          order.push('dispose');
          return Promise.resolve();
        },
      }),
    );
    const engine: EngineRunner = {
      run: () => {
        order.push('engine');
        return Promise.resolve({ kind: 'finished', exitCode: 0 });
      },
    };
    let seen: unknown;
    const result = await runInWorkspace(
      engine,
      port.port,
      job(),
      () => undefined,
      (finished) => {
        order.push('callback');
        seen = finished;
        return Promise.resolve();
      },
    );
    expect(order).toEqual(['engine', 'callback', 'dispose']);
    expect(seen).toEqual({
      workspaceDirectory: join(scratch.path(), 'ws'),
      result: { kind: 'finished', exitCode: 0 },
    });
    expect(result).toEqual({ kind: 'finished', exitCode: 0 });
  });

  it('runInWorkspace_CallbackThrows_StillDisposesTheWorkspaceAndRethrows', async () => {
    let disposed = 0;
    const port = workspaces((id) =>
      Promise.resolve({
        jobId: id,
        directory: join(scratch.path(), 'ws'),
        abandon: () => undefined,
        dispose: () => {
          disposed += 1;
          return Promise.resolve();
        },
      }),
    );
    const engine: EngineRunner = { run: () => Promise.resolve({ kind: 'finished', exitCode: 0 }) };
    await expect(
      runInWorkspace(
        engine,
        port.port,
        job(),
        () => undefined,
        () => Promise.reject(new Error('collect broke')),
      ),
    ).rejects.toThrow('collect broke');
    expect(disposed).toBe(1);
  });

  it('runInWorkspace_AbortedResult_CallsTheCallbackWithItAndDisposes', async () => {
    let disposed = 0;
    const port = workspaces((id) =>
      Promise.resolve({
        jobId: id,
        directory: join(scratch.path(), 'ws'),
        abandon: () => undefined,
        dispose: () => {
          disposed += 1;
          return Promise.resolve();
        },
      }),
    );
    const engine: EngineRunner = { run: () => Promise.resolve({ kind: 'aborted' }) };
    let seen: unknown;
    await runInWorkspace(
      engine,
      port.port,
      job(),
      () => undefined,
      (finished) => {
        seen = finished;
        return Promise.resolve();
      },
    );
    expect(seen).toEqual({
      workspaceDirectory: join(scratch.path(), 'ws'),
      result: { kind: 'aborted' },
    });
    expect(disposed).toBe(1);
  });
});

describe('CliError refusal shape', () => {
  it('preflightSandbox_Refusal_IsACliErrorWithCode', async () => {
    const error = await refusalOf(
      preflightSandbox(sandboxConfig(), {
        platform: 'darwin',
        uid: 1000,
        gid: 1000,
        env: {},
      }),
    );
    expect(error).toBeInstanceOf(CliError);
  });
});
