// Which addresses a job may never reach or may reach only through its proxy, and how the agent
// pins names to addresses before a proxy rule is written. The proxy itself never resolves a name.
import { lookup } from 'node:dns/promises';
import { BlockList, isIPv4 } from 'node:net';

import type { Endpoint } from './types.js';

export type AddressClass = 'never' | 'private' | 'public';

/** An endpoint whose name the agent resolved; `address` is what the proxy is told to reach. */
export interface PinnedEndpoint extends Endpoint {
  readonly address: string;
}

export type HostLookup = (host: string) => Promise<readonly string[]>;

const never = new BlockList();
for (const [network, prefix] of [
  ['0.0.0.0', 8],
  ['127.0.0.0', 8],
  ['169.254.0.0', 16],
  ['224.0.0.0', 4],
  ['240.0.0.0', 4],
] as const) {
  never.addSubnet(network, prefix, 'ipv4');
}

const privateNetworks = new BlockList();
for (const [network, prefix] of [
  ['10.0.0.0', 8],
  ['172.16.0.0', 12],
  ['192.168.0.0', 16],
  ['100.64.0.0', 10],
  ['198.18.0.0', 15],
] as const) {
  privateNetworks.addSubnet(network, prefix, 'ipv4');
}

/** The agent's resolver: IPv4 answers of a host name, never addresses from another family. */
export const defaultLookup: HostLookup = async (host) => {
  const answers = await lookup(host, { family: 4, all: true });
  return answers.map((answer) => answer.address);
};

/** Classifies an IPv4 literal; IPv6 is not a value any sandbox source can hold. */
export function classifyAddress(address: string): AddressClass {
  if (!isIPv4(address)) {
    throw new TypeError('classifyAddress needs an IPv4 address');
  }
  if (never.check(address, 'ipv4')) {
    return 'never';
  }
  return privateNetworks.check(address, 'ipv4') ? 'private' : 'public';
}

/**
 * Resolves each endpoint once and keeps the first answer as its pin. An endpoint is refused when
 * its lookup fails, yields no IPv4 answer, or any answer is an address it may not reach.
 */
export async function pinEndpoints(
  entries: readonly Endpoint[],
  lookupHost: HostLookup = defaultLookup,
): Promise<{ allowed: PinnedEndpoint[]; refused: Endpoint[] }> {
  const allowed: PinnedEndpoint[] = [];
  const refused: Endpoint[] = [];
  for (const entry of entries) {
    const address = await pinOne(entry, lookupHost);
    if (address === undefined) {
      refused.push(entry);
    } else {
      allowed.push(Object.freeze({ ...entry, address }));
    }
  }
  return { allowed, refused };
}

async function pinOne(entry: Endpoint, lookupHost: HostLookup): Promise<string | undefined> {
  if (isIPv4(entry.host)) {
    return reachable(entry, [entry.host]) ? entry.host : undefined;
  }
  let answers: readonly string[];
  try {
    answers = await lookupHost(entry.host);
  } catch {
    return undefined;
  }
  const ipv4 = answers.filter((answer) => isIPv4(answer));
  const first = ipv4[0];
  return first !== undefined && reachable(entry, ipv4) ? first : undefined;
}

function reachable(entry: Endpoint, addresses: readonly string[]): boolean {
  return addresses.every((address) => {
    const kind = classifyAddress(address);
    return kind !== 'never' && (kind !== 'private' || entry.private);
  });
}
