// The job's only way out: an HTTP CONNECT proxy that runs outside the guest. It opens a tunnel only
// to a declared origin, resolves the name itself, refuses it if any answer is not public, and
// connects to the address it checked, so a name cannot change between the check and the connect.
import http from 'node:http';
import net from 'node:net';
import { Resolver } from 'node:dns/promises';
import { isPublicAddress } from './address.mjs';

const MAX_ORIGINS = 10;
const CONNECT_MS = 5000;
// The guest chooses what it asks for and how often, so its log is bounded here.
const LOG_LINES = 1000;
const LOG_CHARS = 256;

const { listen, port, origins, platform, resolver: server } = JSON.parse(process.argv[2]);
if (origins.length === 0 || origins.length > MAX_ORIGINS) {
  throw new Error(`filter: ${origins.length} origins, expected 1 to ${MAX_ORIGINS}`);
}
const declared = new Set(origins);
// The platform's own addresses are public, so the range rule alone would let a name point at them.
const owned = new net.BlockList();
for (const address of platform) owned.addAddress(address, net.isIPv4(address) ? 'ipv4' : 'ipv6');
const resolver = new Resolver({ timeout: 2000, tries: 2 });
resolver.setServers([server]);

let logged = 0;

function record(authority, entry) {
  logged += 1;
  if (logged === LOG_LINES + 1) console.log(JSON.stringify({ unrecorded: 'log limit reached' }));
  if (logged > LOG_LINES) return;
  console.log(JSON.stringify({ authority: authority.slice(0, LOG_CHARS), ...entry }));
}

/** Host and port of a request that is not a tunnel: never its path or query. */
function hostOf(url) {
  try {
    return new URL(url).host;
  } catch {
    return 'unparsed';
  }
}

async function lookup(resolve) {
  try {
    return await resolve;
  } catch (error) {
    if (error.code === 'ENODATA' || error.code === 'ENOTFOUND') return [];
    throw error;
  }
}

/** Returns the checked addresses of a declared origin, or the reason it is refused. */
async function check(authority) {
  if (!declared.has(authority)) return { refused: 'not-declared' };
  const cut = authority.lastIndexOf(':');
  const host = authority.slice(0, cut);
  if (host.startsWith('[') || net.isIP(host)) return { refused: 'address-literal' };
  const answers = await Promise.all([
    lookup(resolver.resolve4(host)),
    lookup(resolver.resolve6(host)),
  ]);
  const addresses = answers.flat();
  if (addresses.length === 0) return { refused: 'no-address' };
  if (!addresses.every(isPublicAddress)) return { refused: 'non-public-address', addresses };
  if (addresses.some((a) => owned.check(a, net.isIPv4(a) ? 'ipv4' : 'ipv6'))) {
    return { refused: 'platform-address', addresses };
  }
  return { addresses, port: Number(authority.slice(cut + 1)) };
}

function open(address, port) {
  return new Promise((resolve, reject) => {
    const socket = net.connect({ host: address, port, timeout: CONNECT_MS });
    socket.once('connect', () => {
      socket.setTimeout(0);
      resolve(socket);
    });
    socket.once('timeout', () => socket.destroy(new Error('connect-timeout')));
    socket.once('error', reject);
  });
}

async function tunnel(request, client, head) {
  client.on('error', () => client.destroy());
  const authority = request.url.toLowerCase();
  const log = (entry) => record(authority, entry);
  const refuse = (entry) => {
    log(entry);
    client.end('HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n');
  };
  const verdict = await check(authority).catch((error) => ({ refused: `resolve-${error.code}` }));
  if (verdict.refused) return refuse(verdict);
  for (const address of verdict.addresses) {
    const upstream = await open(address, verdict.port).catch(() => null);
    if (upstream === null) continue;
    log({ connected: address });
    upstream.on('error', () => client.destroy());
    client.on('close', () => upstream.destroy());
    client.write('HTTP/1.1 200 Connection Established\r\n\r\n');
    upstream.write(head);
    upstream.pipe(client);
    client.pipe(upstream);
    return undefined;
  }
  return refuse({ refused: 'unreachable' });
}

for (const host of listen) {
  const proxy = http.createServer((request, response) => {
    record(hostOf(request.url), { refused: 'not-connect' });
    response.writeHead(403, { 'content-length': '0' }).end();
  });
  proxy.on('connect', (request, client, head) => void tunnel(request, client, head));
  proxy.maxConnections = 64;
  proxy.listen(port, host);
}
