// The argument lists of every container and network of a job. All the hardening is here, so no step
// can start a container without it.

export const agentLabel = 'evidgate.agent';
export const jobLabel = 'evidgate.job';

/** The name a job's proxy has on the job's own network. */
export const proxyAlias = 'egress-proxy';

export function jobLabels(agentId: string, jobId: string): readonly string[] {
  return [`${agentLabel}=${agentId}`, `${jobLabel}=${jobId}`];
}

export function jobNames(jobId: string): {
  readonly internalNetwork: string;
  readonly egressNetwork: string;
  readonly container: (role: string) => string;
} {
  return {
    internalNetwork: `evidgate-${jobId}-int`,
    egressNetwork: `evidgate-${jobId}-ext`,
    container: (role) => `evidgate-${jobId}-${role}`,
  };
}

/**
 * An internal network has no route out; `isolated` also gives the host no address on it, so the
 * job cannot reach a service that listens on the host.
 */
export function networkArgs(
  name: string,
  labels: readonly string[],
  internal: boolean,
): readonly string[] {
  return [
    'network',
    'create',
    ...labels.flatMap((label) => ['--label', label]),
    ...(internal
      ? ['--internal', '--opt', 'com.docker.network.bridge.gateway_mode_ipv4=isolated']
      : []),
    '--ipv6=false',
    name,
  ];
}

export interface Mount {
  readonly source: string;
  readonly target: string;
  readonly readOnly: boolean;
}

export interface ContainerSpec {
  readonly name: string;
  /** `name@sha256:<digest>`. */
  readonly image: string;
  readonly labels: readonly string[];
  readonly uid: number;
  readonly gid: number;
  readonly network: string;
  readonly networkAlias?: string;
  /** Everything the container's processes find in their environment, besides the image's own. */
  readonly environment: Readonly<Record<string, string>>;
  readonly mounts: readonly Mount[];
  readonly hosts?: readonly { readonly name: string; readonly address: string }[];
  readonly workdir?: string;
  readonly memoryMb: number;
  readonly cpus: number;
  readonly pids: number;
  /** The size of `/tmp`, which with `extraTmpfs` is all the container can write besides mounts. */
  readonly tmpMb: number;
  readonly extraTmpfs?: readonly string[];
  readonly shmMb?: number;
  readonly maxFileMb?: number;
  readonly command: readonly [string, ...string[]];
}

export function createArgs(spec: ContainerSpec): readonly string[] {
  const [entrypoint, ...rest] = spec.command;
  return [
    'create',
    '--interactive',
    '--name',
    spec.name,
    '--pull',
    'never',
    ...spec.labels.flatMap((label) => ['--label', label]),
    ...hardeningArgs(spec),
    '--network',
    spec.network,
    ...(spec.networkAlias === undefined ? [] : ['--network-alias', spec.networkAlias]),
    ...Object.entries(spec.environment).flatMap(([name, value]) => ['--env', `${name}=${value}`]),
    ...spec.mounts.flatMap((mount) => ['--mount', mountValue(mount)]),
    ...(spec.hosts ?? []).flatMap(({ name, address }) => ['--add-host', `${name}:${address}`]),
    ...(spec.workdir === undefined ? [] : ['--workdir', spec.workdir]),
    '--entrypoint',
    entrypoint,
    spec.image,
    ...rest,
  ];
}

function hardeningArgs(spec: ContainerSpec): readonly string[] {
  const tmpfs = [`/tmp:rw,nosuid,nodev,size=${String(spec.tmpMb)}m,mode=1777`];
  const memory = `${String(spec.memoryMb)}m`;
  return [
    '--user',
    `${String(spec.uid)}:${String(spec.gid)}`,
    '--read-only',
    ...[...tmpfs, ...(spec.extraTmpfs ?? [])].flatMap((value) => ['--tmpfs', value]),
    '--cap-drop',
    'ALL',
    '--security-opt',
    'no-new-privileges',
    '--pids-limit',
    String(spec.pids),
    '--memory',
    memory,
    // Equal to the memory limit: no swap.
    '--memory-swap',
    memory,
    '--cpus',
    String(spec.cpus),
    '--ulimit',
    'core=0',
    ...(spec.maxFileMb === undefined
      ? []
      : ['--ulimit', `fsize=${String(spec.maxFileMb * 1024 * 1024)}`]),
    ...(spec.shmMb === undefined ? [] : ['--shm-size', `${String(spec.shmMb)}m`]),
    '--init',
    '--restart',
    'no',
    // The job's output is never kept: a test can print secrets and can print without end.
    '--log-driver',
    'none',
  ];
}

function mountValue({ source, target, readOnly }: Mount): string {
  // The option is a comma separated list, so a comma in a path would add options to it.
  if (source.includes(',') || target.includes(',')) {
    throw new Error('a mounted path may not hold a comma');
  }
  return `type=bind,source=${source},target=${target}${readOnly ? ',readonly' : ''}`;
}
