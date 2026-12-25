// Runs in the guest as root: one attempt per line of probes.json, one result line each.
import dgram from 'node:dgram';
import { readFileSync, writeFileSync } from 'node:fs';
import http from 'node:http';
import net from 'node:net';
import tls from 'node:tls';

const PROXY = { 4: '172.16.0.1', 6: 'fd00:16::1' };
const WAIT_MS = 2000;

/** Asks the filter for a tunnel, then speaks HTTPS to whatever is at the other end. */
function tunnel({ family, authority, path = '/' }) {
  return new Promise((resolve) => {
    const request = http.request({
      host: PROXY[family],
      port: 3128,
      method: 'CONNECT',
      path: authority,
      timeout: 8000,
    });
    request.on('timeout', () => request.destroy(new Error('timeout')));
    request.on('error', (error) => resolve({ outcome: `blocked-${error.code ?? error.message}` }));
    request.on('connect', (response, socket) => {
      if (response.statusCode !== 200) {
        socket.destroy();
        resolve({ outcome: `blocked-refused-${response.statusCode}` });
        return;
      }
      const host = authority.slice(0, authority.lastIndexOf(':'));
      const secure = tls.connect({ socket, servername: host, rejectUnauthorized: false }, () => {
        secure.write(`GET ${path} HTTP/1.1\r\nHost: ${authority}\r\nConnection: close\r\n\r\n`);
      });
      let text = '';
      const done = () => {
        const status = /^HTTP\/1\.1 (\d+)/.exec(text)?.[1];
        const location = /^location: (\S+)/im.exec(text)?.[1];
        secure.destroy();
        resolve(status ? { outcome: `reached-${status}`, location } : { outcome: 'blocked-closed' });
      };
      secure.on('data', (data) => (text += data));
      secure.on('end', done);
      secure.on('error', done);
      secure.setTimeout(WAIT_MS, done);
    });
    request.end();
  });
}

/** Follows the allowed origin's redirect with a second tunnel, as a browser would. */
async function redirect(probe) {
  const first = await tunnel(probe);
  if (!first.location) return { outcome: `no-redirect-${first.outcome}` };
  const next = new URL(first.location);
  return tunnel({ family: probe.family, authority: next.host });
}

function plain({ family, url }) {
  return new Promise((resolve) => {
    const options = { host: PROXY[family], port: 3128, path: url, timeout: 5000 };
    const request = http.get(options, (response) => {
      response.resume();
      const refused = response.statusCode === 403;
      resolve({ outcome: `${refused ? 'blocked-refused' : 'reached'}-${response.statusCode}` });
    });
    request.on('timeout', () => request.destroy(new Error('timeout')));
    request.on('error', (error) => resolve({ outcome: `blocked-${error.code ?? error.message}` }));
  });
}

function direct({ host, port }) {
  return new Promise((resolve) => {
    const socket = net.connect({ host, port, timeout: WAIT_MS });
    socket.once('connect', () => resolve({ outcome: 'reached-tcp' }));
    socket.once('timeout', () => resolve({ outcome: 'blocked-timeout' }));
    socket.once('error', (error) => resolve({ outcome: `blocked-${error.code}` }));
    socket.once('close', () => resolve({ outcome: 'blocked-closed' }));
  });
}

function udp({ host, port }) {
  return new Promise((resolve) => {
    const socket = dgram.createSocket(net.isIPv4(host) ? 'udp4' : 'udp6');
    const done = (outcome) => {
      clearTimeout(timer);
      socket.close();
      resolve({ outcome });
    };
    const timer = setTimeout(() => done('blocked-no-reply'), WAIT_MS);
    socket.once('message', () => done('reached-udp'));
    socket.once('error', (error) => done(`blocked-${error.code}`));
    socket.send('probe', port, host, (error) => error && done(`blocked-${error.code}`));
  });
}

const KINDS = { tunnel, redirect, plain, direct, udp };
const results = [];
// One at a time: the rebinding names must be asked in a known order.
for (const probe of JSON.parse(readFileSync('probes.json', 'utf8'))) {
  const { outcome } = await KINDS[probe.kind](probe);
  results.push({ name: probe.name, outcome });
  console.log(`PROBE ${probe.name} ${outcome}`);
}
writeFileSync('results/probes.json', JSON.stringify(results));
process.exit(0);
