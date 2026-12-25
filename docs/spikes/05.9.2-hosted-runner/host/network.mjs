// The job's network namespace: one tap device towards the guest, and rules that let the guest reach
// the filter and nothing else. Run by the supervisor, as root of the job container only.
import { execFileSync } from 'node:child_process';
import dgram from 'node:dgram';
import net from 'node:net';
import { VMM_UID } from './vmm.mjs';
import { ADDRESSES, GATEWAY4, GATEWAY6, PROXY_PORT, TCP_PORTS, UDP_PORTS } from './topology.mjs';

const RULES = `table inet job {
  chain input {
    type filter hook input priority 0; policy accept;
    iifname "tap0" ip daddr ${GATEWAY4} tcp dport ${PROXY_PORT} accept
    iifname "tap0" ip6 daddr ${GATEWAY6} tcp dport ${PROXY_PORT} accept
    iifname "tap0" icmpv6 type { nd-neighbor-solicit, nd-neighbor-advert } accept
    iifname "tap0" counter drop
  }
  chain forward {
    type filter hook forward priority 0; policy drop;
  }
  chain output {
    type filter hook output priority 0; policy accept;
    meta skuid ${VMM_UID} counter drop
  }
}
`;

const ip = (...args) => execFileSync('ip', args);

export function setUpNetwork({ owner, filtered }) {
  ip('link', 'set', 'lo', 'up');
  ip('tuntap', 'add', 'tap0', 'mode', 'tap', 'user', String(owner));
  ip('addr', 'add', `${GATEWAY4}/30`, 'dev', 'tap0');
  ip('-6', 'addr', 'add', `${GATEWAY6}/64`, 'dev', 'tap0', 'nodad');
  ip('link', 'set', 'tap0', 'up');
  for (const address of Object.values(ADDRESSES)) {
    const length = net.isIPv4(address) ? 32 : 128;
    ip('addr', 'add', `${address}/${length}`, 'dev', 'lo', ...(length === 128 ? ['nodad'] : []));
  }
  if (filtered) execFileSync('nft', ['-f', '-'], { input: RULES });
}

/** The kernel's own count of packets the drop rule has seen. */
export function droppedPackets() {
  const listing = execFileSync('nft', ['list', 'chain', 'inet', 'job', 'input']).toString();
  return Number(/counter packets (\d+)/.exec(listing)?.[1] ?? 0);
}

function reachTcp(host, port) {
  return new Promise((resolve) => {
    const socket = net.connect({ host, port, timeout: 1000 });
    socket.once('connect', () => resolve(true));
    socket.once('timeout', () => resolve(false));
    socket.once('error', () => resolve(false));
    socket.once('close', () => resolve(false));
  });
}

function reachUdp(host, port) {
  return new Promise((resolve) => {
    const socket = dgram.createSocket(net.isIPv4(host) ? 'udp4' : 'udp6');
    const done = (reached) => {
      clearTimeout(timer);
      socket.close();
      resolve(reached);
    };
    const timer = setTimeout(() => done(false), 1000);
    socket.once('message', () => done(true));
    socket.send('control', port, host);
  });
}

/** Positive control from the job's side of the tap: every sink a guest must not reach answers. */
export async function controlSinks() {
  const attempts = [];
  for (const address of Object.values(ADDRESSES)) {
    for (const port of TCP_PORTS) attempts.push(reachTcp(address, port));
    for (const port of UDP_PORTS) attempts.push(reachUdp(address, port));
  }
  const results = await Promise.all(attempts);
  return { reached: results.filter(Boolean).length, of: results.length };
}
