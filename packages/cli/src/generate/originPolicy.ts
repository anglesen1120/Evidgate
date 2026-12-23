// Which hosts the exploration browser may reach, and at which addresses. The policy owns the
// approved origins and the address class pinned at session start; the guard proxy asks it
// for the one validated IP to connect to, so a name that later resolves elsewhere is refused.
import { lookup } from 'node:dns/promises';
import { BlockList, isIP } from 'node:net';

import { CliError } from '../errors.js';

export type AddressClass = 'public' | 'private' | 'loopback';

export type RefusalReason =
  'origin_not_allowed' | 'address_blocked' | 'address_class_changed' | 'unresolvable';

/** A refused connection. The message is fixed text: never a host, path or address. */
export class PolicyRefusal extends Error {
  readonly reason: RefusalReason;

  constructor(reason: RefusalReason) {
    super(`connection refused: ${reason}`);
    this.name = 'PolicyRefusal';
    this.reason = reason;
  }
}

export interface Origin {
  readonly scheme: 'http' | 'https';
  /** Lower case, no brackets, no trailing dot. */
  readonly host: string;
  readonly port: number;
}

export type Resolver = (host: string) => Promise<readonly string[]>;

export interface OriginPolicy {
  readonly origins: readonly Origin[];
  /** Resolves every approved host once and pins the single address class they share. */
  start(): Promise<AddressClass>;
  /** True for an http(s)/ws(s) URL whose scheme, host and port match an approved origin. */
  allowsUrl(url: string): boolean;
  /**
   * Every validated IP of the pinned class for `host:port`, in resolver order; the caller
   * tries them in turn. Throws `PolicyRefusal` unless all answers are in the pinned class.
   */
  connectTargets(host: string, port: number): Promise<readonly string[]>;
}

export interface OriginPolicyOptions {
  readonly allowedOrigins: readonly string[];
  /** Defaults to the system resolver; tests inject one to simulate rebinding. */
  readonly resolver?: Resolver;
}

function subnets(entries: readonly (readonly [string, number])[]): BlockList {
  const list = new BlockList();
  for (const [network, prefix] of entries) {
    list.addSubnet(network, prefix, network.includes(':') ? 'ipv6' : 'ipv4');
  }
  return list;
}

// Link-local, cloud metadata endpoints, unspecified, multicast/reserved, and tunnel ranges
// that embed another IPv4 address (6to4, NAT64) whose class would be hidden from the pin.
const blocked = subnets([
  ['0.0.0.0', 8],
  ['169.254.0.0', 16],
  ['224.0.0.0', 4],
  ['240.0.0.0', 4],
  ['192.0.0.192', 32],
  ['100.100.100.200', 32],
  ['168.63.129.16', 32],
  ['::', 96],
  ['fe80::', 10],
  ['ff00::', 8],
  ['fd00:ec2::254', 128],
  ['2002::', 16],
  ['64:ff9b::', 96],
  ['64:ff9b:1::', 48],
]);
const loopback = subnets([
  ['127.0.0.0', 8],
  ['::1', 128],
]);
const privateRanges = subnets([
  ['10.0.0.0', 8],
  ['172.16.0.0', 12],
  ['192.168.0.0', 16],
  ['100.64.0.0', 10],
  ['198.18.0.0', 15],
  ['fc00::', 7],
  ['fec0::', 10],
]);

/** The class of one IP literal, or `blocked`. Anything unparseable is blocked. */
export function classifyAddress(address: string): AddressClass | 'blocked' {
  const family = address.includes('%') ? 0 : isIP(address);
  if (family === 0) {
    return 'blocked';
  }
  const type = family === 4 ? 'ipv4' : 'ipv6';
  // Loopback first: `::1` also sits inside the blocked `::/96`. Mapped IPv4 addresses
  // (`::ffff:a.b.c.d`) match the IPv4 ranges.
  if (loopback.check(address, type)) {
    return 'loopback';
  }
  if (blocked.check(address, type)) {
    return 'blocked';
  }
  return privateRanges.check(address, type) ? 'private' : 'public';
}

function normaliseHost(hostname: string): string {
  const unbracketed =
    hostname.startsWith('[') && hostname.endsWith(']') ? hostname.slice(1, -1) : hostname;
  const lower = unbracketed.toLowerCase();
  return lower.endsWith('.') ? lower.slice(0, -1) : lower;
}

export function hostPortKey(host: string, port: number): string {
  return `${normaliseHost(host)}:${port}`;
}

/** Parses an http(s) origin; throws `origin_not_allowed` without echoing the input. */
export function parseOrigin(value: string): Origin {
  let url: URL;
  try {
    url = new URL(value);
  } catch {
    throw new CliError('an approved origin is not a valid URL', { code: 'origin_not_allowed' });
  }
  if ((url.protocol !== 'http:' && url.protocol !== 'https:') || url.hostname === '') {
    throw new CliError('an approved origin is not an http(s) origin', {
      code: 'origin_not_allowed',
    });
  }
  const scheme = url.protocol === 'https:' ? 'https' : 'http';
  const port = url.port === '' ? (scheme === 'https' ? 443 : 80) : Number(url.port);
  return { scheme, host: normaliseHost(url.hostname), port };
}

const systemResolver: Resolver = async (host) =>
  (await lookup(host, { all: true, verbatim: true })).map((entry) => entry.address);

// A ws(s) URL is the same origin as its http(s) twin.
const originScheme: Readonly<Record<string, 'http' | 'https'>> = {
  'http:': 'http',
  'https:': 'https',
  'ws:': 'http',
  'wss:': 'https',
};

async function resolveHost(resolver: Resolver, host: string): Promise<readonly string[]> {
  return isIP(host) === 0 ? resolver(host) : [host];
}

/** Resolves every approved host and requires one non-blocked class across all answers. */
async function pinOrigins(origins: readonly Origin[], resolver: Resolver): Promise<AddressClass> {
  if (origins.length === 0) {
    throw new CliError('no approved origin was given', { code: 'origin_not_allowed' });
  }
  const classes = new Set<AddressClass>();
  for (const host of new Set(origins.map((origin) => origin.host))) {
    let addresses: readonly string[];
    try {
      addresses = await resolveHost(resolver, host);
    } catch {
      addresses = [];
    }
    if (addresses.length === 0) {
      throw new CliError('an approved origin does not resolve', { code: 'origin_not_allowed' });
    }
    for (const address of addresses) {
      const found = classifyAddress(address);
      if (found === 'blocked') {
        throw new CliError('an approved origin resolves to a link-local or reserved address', {
          code: 'origin_not_allowed',
        });
      }
      classes.add(found);
    }
  }
  const [only, ...rest] = classes;
  if (only === undefined || rest.length > 0) {
    throw new CliError('the approved origins resolve to more than one address class', {
      code: 'origin_not_allowed',
    });
  }
  return only;
}

function allowsOriginUrl(value: string, originKeys: ReadonlySet<string>): boolean {
  let url: URL;
  try {
    url = new URL(value);
  } catch {
    return false;
  }
  const scheme = originScheme[url.protocol];
  if (scheme === undefined) {
    return false;
  }
  const port = url.port === '' ? (scheme === 'https' ? 443 : 80) : Number(url.port);
  return originKeys.has(`${scheme}://${hostPortKey(url.hostname, port)}`);
}

async function connectToPinnedClass(
  options: {
    readonly resolver: Resolver;
    readonly hostPorts: ReadonlySet<string>;
    readonly pinned: AddressClass | undefined;
  },
  host: string,
  port: number,
): Promise<readonly string[]> {
  const { resolver, hostPorts, pinned } = options;
  if (pinned === undefined || !hostPorts.has(hostPortKey(host, port))) {
    throw new PolicyRefusal('origin_not_allowed');
  }
  let addresses: readonly string[];
  try {
    addresses = await resolveHost(resolver, normaliseHost(host));
  } catch {
    throw new PolicyRefusal('unresolvable');
  }
  if (addresses.length === 0) {
    throw new PolicyRefusal('unresolvable');
  }
  for (const address of addresses) {
    const found = classifyAddress(address);
    if (found === 'blocked') {
      throw new PolicyRefusal('address_blocked');
    }
    if (found !== pinned) {
      throw new PolicyRefusal('address_class_changed');
    }
  }
  return addresses;
}

export function createOriginPolicy(options: OriginPolicyOptions): OriginPolicy {
  const resolver = options.resolver ?? systemResolver;
  const origins = options.allowedOrigins.map(parseOrigin);
  const hostPorts = new Set(origins.map((origin) => hostPortKey(origin.host, origin.port)));
  const originKeys = new Set(
    origins.map((origin) => `${origin.scheme}://${hostPortKey(origin.host, origin.port)}`),
  );
  let pinned: AddressClass | undefined;
  return {
    origins,
    async start() {
      pinned = await pinOrigins(origins, resolver);
      return pinned;
    },
    allowsUrl(value) {
      return allowsOriginUrl(value, originKeys);
    },
    connectTargets(host, port) {
      return connectToPinnedClass({ resolver, hostPorts, pinned }, host, port);
    },
  };
}
