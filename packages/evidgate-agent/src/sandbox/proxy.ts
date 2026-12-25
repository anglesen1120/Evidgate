// A job's two networks and the forward proxy between them: the job's containers sit on the internal
// one, which has no route out, and only the proxy has a leg on the other.
import type { Clock } from '../clock.js';

import { createArgs, jobNames, networkArgs, proxyAlias } from './containerArgs.js';
import type { PinnedEndpoint } from './egress.js';
import { proxyScript } from './scripts.js';
import { proxyPort, squidConfig } from './squid.js';
import type { ContainerRuntime } from './types.js';

const commandTimeoutMs = 60_000;
const readyAttempts = 100;
const readyPauseMs = 100;
// Succeeds once a socket listens on the proxy's port. The image has no bash and no network tool, so
// the kernel's own socket table is read: the port in hexadecimal, then the listening state.
const hexPort = proxyPort.toString(16).toUpperCase().padStart(4, '0');
const probe = `grep -qs ':${hexPort} [0-9A-F]*:0000 0A' /proc/net/tcp /proc/net/tcp6`;

export interface ProxyHost {
  readonly runtime: ContainerRuntime;
  readonly clock: Clock;
  readonly image: string;
  readonly uid: number;
  readonly gid: number;
  readonly jobId: string;
  readonly labels: readonly string[];
}

export async function createNetworks(host: ProxyHost): Promise<boolean> {
  const names = jobNames(host.jobId);
  const created = await command(host, networkArgs(names.internalNetwork, host.labels, true));
  return created && (await command(host, networkArgs(names.egressNetwork, host.labels, false)));
}

/** Starts the proxy of one step, allowing `allow` and nothing else, and waits until it listens. */
export async function startProxy(
  host: ProxyHost,
  name: string,
  allow: readonly PinnedEndpoint[],
  signal: AbortSignal,
): Promise<boolean> {
  const names = jobNames(host.jobId);
  const args = createArgs({
    name,
    image: host.image,
    labels: host.labels,
    uid: host.uid,
    gid: host.gid,
    network: names.internalNetwork,
    networkAlias: proxyAlias,
    environment: { SQUID_CONF: squidConfig(allow) },
    mounts: [],
    // The only names the proxy can resolve, at the addresses the agent has checked.
    hosts: allow
      .filter((entry) => entry.host !== entry.address)
      .map((entry) => ({ name: entry.host, address: entry.address })),
    memoryMb: 256,
    cpus: 1,
    pids: 128,
    tmpMb: 64,
    // The image declares these as volumes, which would otherwise be left on the host.
    extraTmpfs: ['/var/log/squid:size=1m', '/var/spool/squid:size=1m'],
    command: ['sh', '-c', proxyScript],
  });
  const started =
    (await command(host, args)) &&
    (await command(host, ['network', 'connect', names.egressNetwork, name])) &&
    (await command(host, ['start', name]));
  return started && (await listens(host, name, signal));
}

async function listens(host: ProxyHost, name: string, signal: AbortSignal): Promise<boolean> {
  for (let attempt = 0; attempt < readyAttempts && !signal.aborted; attempt += 1) {
    if (await command(host, ['exec', name, 'sh', '-c', probe])) {
      return true;
    }
    await host.clock.sleep(readyPauseMs, signal).catch(() => undefined);
  }
  return false;
}

// Not ended by the job's stop: an interrupted create could still appear after the cleanup listed.
async function command(host: ProxyHost, args: readonly string[]): Promise<boolean> {
  const result = await host.runtime.run(args, { timeoutMs: commandTimeoutMs, discardOutput: true });
  return result.code === 0;
}
