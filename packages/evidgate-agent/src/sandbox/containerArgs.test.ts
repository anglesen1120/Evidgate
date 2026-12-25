// The argument lists of every container and network: all the hardening is built here, so a step
// receives it without its own choices.
import { describe, expect, it } from 'vitest';

import {
  agentLabel,
  createArgs,
  jobLabel,
  jobLabels,
  jobNames,
  networkArgs,
  proxyAlias,
  type ContainerSpec,
} from './containerArgs.js';

interface SpecOverrides extends Omit<Partial<ContainerSpec>, 'workdir' | 'maxFileMb'> {
  readonly workdir?: string | undefined;
  readonly maxFileMb?: number | undefined;
}

function spec(overrides: SpecOverrides = {}): ContainerSpec {
  const { workdir, maxFileMb, ...rest } = overrides;
  const chosenWorkdir = 'workdir' in overrides ? workdir : '/';
  const chosenMaxFile = 'maxFileMb' in overrides ? maxFileMb : 2048;
  return {
    ...(chosenWorkdir === undefined ? {} : { workdir: chosenWorkdir }),
    ...(chosenMaxFile === undefined ? {} : { maxFileMb: chosenMaxFile }),
    name: 'job-test',
    image: 'repo/img@sha256:abc',
    labels: ['a=1'],
    uid: 1000,
    gid: 1001,
    network: 'net-int',
    environment: { HOME: '/tmp', CI: '1' },
    mounts: [{ source: '/srv/w', target: '/workspace', readOnly: false }],
    memoryMb: 1024,
    cpus: 2,
    pids: 512,
    tmpMb: 1024,
    command: ['sh', '-c', 'echo hi', 'arg'],
    ...rest,
  };
}

function flag(args: readonly string[], name: string): string[] {
  return args.flatMap((value, index) => (args[index - 1] === name ? [value] : []));
}

describe('job labels and names', () => {
  it('jobLabels_AgentAndJob_BothLabelNamesAreSet', () => {
    expect(jobLabels('agent-1', 'job-1')).toEqual([`${agentLabel}=agent-1`, `${jobLabel}=job-1`]);
  });

  it('jobNames_JobId_NetworksAndContainerNamesShareTheJobId', () => {
    const names = jobNames('abc');
    expect(names.internalNetwork).toBe('evidgate-abc-int');
    expect(names.egressNetwork).toBe('evidgate-abc-ext');
    expect(names.container('test')).toBe('evidgate-abc-test');
  });

  it('networkArgs_InternalNetwork_IsInternalAndIsolatedFromTheHost', () => {
    expect(networkArgs('int', ['a=1', 'b=2'], true)).toEqual([
      'network',
      'create',
      '--label',
      'a=1',
      '--label',
      'b=2',
      '--internal',
      '--opt',
      'com.docker.network.bridge.gateway_mode_ipv4=isolated',
      '--ipv6=false',
      'int',
    ]);
  });

  it('networkArgs_EgressNetwork_HasNoInternalOption', () => {
    const args = networkArgs('ext', ['a=1'], false);
    expect(args).toEqual(['network', 'create', '--label', 'a=1', '--ipv6=false', 'ext']);
  });
});

describe('createArgs', () => {
  it('createArgs_MinimalSpec_EveryHardeningFlagIsSet', () => {
    const args = createArgs(spec());
    expect(args.slice(0, 4)).toEqual(['create', '--interactive', '--name', 'job-test']);
    expect(flag(args, '--pull')).toEqual(['never']);
    expect(flag(args, '--label')).toEqual(['a=1']);
    expect(flag(args, '--user')).toEqual(['1000:1001']);
    expect(args).toContain('--read-only');
    expect(flag(args, '--tmpfs')).toEqual(['/tmp:rw,nosuid,nodev,size=1024m,mode=1777']);
    expect(flag(args, '--cap-drop')).toEqual(['ALL']);
    expect(flag(args, '--security-opt')).toEqual(['no-new-privileges']);
    expect(flag(args, '--pids-limit')).toEqual(['512']);
    expect(flag(args, '--memory')).toEqual(['1024m']);
    expect(flag(args, '--memory-swap')).toEqual(['1024m']);
    expect(flag(args, '--cpus')).toEqual(['2']);
    expect(flag(args, '--ulimit')).toEqual(['core=0', 'fsize=2147483648']);
    expect(args).not.toContain('--shm-size');
    expect(args).toContain('--init');
    expect(flag(args, '--restart')).toEqual(['no']);
    expect(flag(args, '--log-driver')).toEqual(['none']);
    expect(flag(args, '--network')).toEqual(['net-int']);
    expect(flag(args, '--mount')).toEqual(['type=bind,source=/srv/w,target=/workspace']);
    expect(flag(args, '--workdir')).toEqual(['/']);
    expect(args.slice(args.indexOf('--entrypoint'))).toEqual([
      '--entrypoint',
      'sh',
      'repo/img@sha256:abc',
      '-c',
      'echo hi',
      'arg',
    ]);
  });

  it('createArgs_OptionalMembers_AreEmittedOnlyWhenSet', () => {
    const args = createArgs(
      spec({
        networkAlias: proxyAlias,
        environment: { SQUID_CONF: 'http_port 3128' },
        mounts: [{ source: '/opt/r', target: '/opt/evidgate/node_modules/r', readOnly: true }],
        hosts: [{ name: 'git.example.com', address: '93.184.216.34' }],
        extraTmpfs: ['/var/log/squid:size=1m'],
        shmMb: 1024,
        maxFileMb: undefined,
        workdir: undefined,
        command: ['sh', '-c', 'x'],
      }),
    );
    expect(flag(args, '--network-alias')).toEqual([proxyAlias]);
    expect(flag(args, '--env')).toEqual(['SQUID_CONF=http_port 3128']);
    expect(flag(args, '--mount')).toEqual([
      'type=bind,source=/opt/r,target=/opt/evidgate/node_modules/r,readonly',
    ]);
    expect(flag(args, '--add-host')).toEqual(['git.example.com:93.184.216.34']);
    expect(flag(args, '--tmpfs')).toEqual([
      '/tmp:rw,nosuid,nodev,size=1024m,mode=1777',
      '/var/log/squid:size=1m',
    ]);
    expect(flag(args, '--shm-size')).toEqual(['1024m']);
    expect(flag(args, '--ulimit')).toEqual(['core=0']);
    expect(args).not.toContain('--workdir');
  });

  it('createArgs_CommaInAMountPath_Throws', () => {
    expect(() =>
      createArgs(spec({ mounts: [{ source: '/a,b', target: '/c', readOnly: false }] })),
    ).toThrow('comma');
    expect(() =>
      createArgs(spec({ mounts: [{ source: '/a', target: '/b,c', readOnly: true }] })),
    ).toThrow('comma');
  });
});
