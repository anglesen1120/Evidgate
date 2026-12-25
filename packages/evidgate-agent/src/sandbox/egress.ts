// Which addresses a job may never reach or may reach only through its proxy, and how the agent
// pins names to addresses before a proxy rule is written. The proxy itself never resolves a name.
import { lookup } from 'node:dns/promises';
import { BlockList, isIPv4 } from 'node:net';
import { networkInterfaces } from 'node:os';

import type { Endpoint } from './types.js';

export type AddressClass = 'never' | 'private' | 'public';

/** An endpoint whose name the agent resolved; `address` is what the proxy is told to reach. */
export interface PinnedEndpoint extends Endpoint {
  readonly address: string;
}

export type HostLookup = (host: string) => Promise<readonly string[]>;

/** Never reachable: this host, link-local, multicast, reserved, and cloud metadata addresses. */
export const neverRanges = [
  '0.0.0.0/8',
  '127.0.0.0/8',
  '169.254.0.0/16',
  '224.0.0.0/4',
  '240.0.0.0/4',
  '100.100.100.200/32',
  '168.63.129.16/32',
] as const;

/** Reachable only for an entry marked `private`. */
export const privateRanges = [
  '10.0.0.0/8',
  '172.16.0.0/12',
  '192.168.0.0/16',
  '100.64.0.0/10',
  '198.18.0.0/15',
] as const;

function blockList(ranges: readonly string[]): BlockList {
  const list = new BlockList();
  for (const range of ranges) {
    const [network = '', prefix] = range.split('/');
    list.addSubnet(network, Number(prefix), 'ipv4');
  }
  return list;
}

const never = blockList(neverRanges);
const privateNetworks = blockList(privateRanges);

// A resolver that does not answer within this counts as having no answer.
const lookupTimeoutMs = 10_000;

/** The addresses of this host's interfaces: a public one of them is the host, not the internet. */
function hostAddresses(): ReadonlySet<string> {
  return new Set(
    Object.values(networkInterfaces())
      .flatMap((entries) => entries ?? [])
      .map((entry) => entry.address),
  );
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

export interface PinOptions {
  readonly lookup?: HostLookup | undefined;
  /** Ends the waiting for a resolver; what was not resolved by then is refused. */
  readonly signal?: AbortSignal;
  readonly ownAddresses?: ReadonlySet<string>;
}

/**
 * Resolves each endpoint once and keeps the first answer as its pin. An endpoint is refused when
 * its lookup fails, yields no IPv4 answer, or any answer is an address it may not reach.
 */
export async function pinEndpoints(
  entries: readonly Endpoint[],
  options: PinOptions = {},
): Promise<{ allowed: PinnedEndpoint[]; refused: Endpoint[] }> {
  const own = options.ownAddresses ?? hostAddresses();
  const pins = await Promise.all(entries.map((entry) => pinOne(entry, own, options)));
  const allowed: PinnedEndpoint[] = [];
  const refused: Endpoint[] = [];
  for (const [index, entry] of entries.entries()) {
    const address = pins[index];
    if (address === undefined) {
      refused.push(entry);
    } else {
      allowed.push(Object.freeze({ ...entry, address }));
    }
  }
  return { allowed, refused };
}

async function pinOne(
  entry: Endpoint,
  own: ReadonlySet<string>,
  options: PinOptions,
): Promise<string | undefined> {
  if (isIPv4(entry.host)) {
    return reachable(entry, own, [entry.host]) ? entry.host : undefined;
  }
  const answers = await answersInTime(entry.host, options);
  const ipv4 = answers.filter((answer) => isIPv4(answer));
  const first = ipv4[0];
  return first !== undefined && reachable(entry, own, ipv4) ? first : undefined;
}

/** The resolver's answers; none when it fails, is too slow or the signal aborts first. */
async function answersInTime(host: string, options: PinOptions): Promise<readonly string[]> {
  const timeout = AbortSignal.timeout(lookupTimeoutMs);
  const signal =
    options.signal === undefined ? timeout : AbortSignal.any([options.signal, timeout]);
  if (signal.aborted) {
    return [];
  }
  const answers = (options.lookup ?? defaultLookup)(host);
  return new Promise((resolve) => {
    const give = (result: readonly string[]): void => {
      signal.removeEventListener('abort', onAbort);
      resolve(result);
    };
    const onAbort = (): void => {
      give([]);
    };
    signal.addEventListener('abort', onAbort, { once: true });
    answers.then(give, () => {
      give([]);
    });
  });
}

function reachable(
  entry: Endpoint,
  own: ReadonlySet<string>,
  addresses: readonly string[],
): boolean {
  return addresses.every((address) => {
    const kind = classifyAddress(address);
    if (kind === 'private') {
      return entry.private;
    }
    return kind === 'public' && !own.has(address);
  });
}
