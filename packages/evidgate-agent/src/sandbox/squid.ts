// The complete squid.conf of a job's forward proxy. The proxy is the only way out of the job's
// network; it never resolves a name (names come from the job's hosts file) and allows exactly the
// configured host and port pairs, never an address the job must not reach.
import type { Endpoint } from './types.js';

/** The port the proxy listens on inside the job's network. */
export const proxyPort = 3128;

const hostPattern = /^[a-z0-9.-]+$/;
const neverDestinations = [
  '0.0.0.0/8',
  '127.0.0.0/8',
  '169.254.0.0/16',
  '224.0.0.0/4',
  '240.0.0.0/4',
  '::/128',
  '::1/128',
  'fe80::/10',
  'ff00::/8',
  'fd00:ec2::254/128',
];
const privateDestinations = [
  '10.0.0.0/8',
  '172.16.0.0/12',
  '192.168.0.0/16',
  '100.64.0.0/10',
  '198.18.0.0/15',
  'fc00::/7',
];

/**
 * Renders the configuration for `squid -N -f <file>`, run unprivileged with a read-only root and a
 * tmpfs `/tmp`: nothing is cached, logged to disk or left in a pid file.
 */
export function squidConfig(allow: readonly Endpoint[]): string {
  const lines = [
    `http_port ${proxyPort}`,
    'visible_hostname evidgate-proxy',
    'cache deny all',
    'cache_mem 0 MB',
    'access_log none',
    'cache_log /dev/null',
    'pid_filename none',
    'coredump_dir /tmp',
    'shutdown_lifetime 1 seconds',
    'via off',
    'forwarded_for delete',
    // No name server is reachable; names come from the hosts file already written into the container.
    'dns_nameservers 127.0.0.1',
    // `manager` is built in: the proxy's own cache manager pages.
    'http_access deny manager',
  ];
  if (allow.length === 0) {
    lines.push('http_access deny all');
    return `${lines.join('\n')}\n`;
  }
  const privatePairs: string[] = [];
  const publicPairs: string[] = [];
  const pairs: string[] = [];
  allow.forEach((entry, index) => {
    const name = validatedEndpoint(entry, index);
    lines.push(`acl host${index} dstdom_regex -n -i ^${escapeRegex(name.host)}$`);
    lines.push(`acl port${index} port ${name.port}`);
    lines.push(`acl pair${index} all-of host${index} port${index}`);
    pairs.push(`pair${index}`);
    (entry.private ? privatePairs : publicPairs).push(`pair${index}`);
  });
  // Anything not listed is refused before a destination lookup can happen.
  lines.push(`acl allowed any-of ${pairs.join(' ')}`);
  lines.push('http_access deny !allowed');
  lines.push(`acl never_dst dst ${neverDestinations.join(' ')}`);
  lines.push('http_access deny never_dst');
  for (const pair of privatePairs) {
    lines.push(`http_access allow ${pair}`);
  }
  lines.push(`acl private_dst dst ${privateDestinations.join(' ')}`);
  lines.push('http_access deny private_dst');
  for (const pair of publicPairs) {
    lines.push(`http_access allow ${pair}`);
  }
  lines.push('http_access deny all');
  return `${lines.join('\n')}\n`;
}

function validatedEndpoint(entry: Endpoint, index: number): Endpoint {
  if (!hostPattern.test(entry.host)) {
    throw new Error(
      `egress host ${index + 1} is not a lower-case host name or IPv4 address in [a-z0-9.-]`,
    );
  }
  if (!Number.isInteger(entry.port) || entry.port < 1 || entry.port > 65535) {
    throw new Error(`egress port ${index + 1} is not a port number`);
  }
  return entry;
}

/** Escapes every ERE metacharacter so the pattern matches the literal host and nothing else. */
function escapeRegex(text: string): string {
  return text.replace(/[\\^$.*+?()[\]{}|]/g, (character) => `\\${character}`);
}
