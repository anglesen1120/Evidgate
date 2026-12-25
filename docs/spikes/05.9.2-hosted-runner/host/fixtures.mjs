// Test fixtures, not part of the boundary: the allowed HTTPS origin, a sink on every address a job
// must not reach, and a name server whose answers can change. Each event is one JSON line.
import dgram from 'node:dgram';
import { readFileSync } from 'node:fs';
import https from 'node:https';
import net from 'node:net';
import {
  ADDRESSES,
  GATEWAY4,
  ORIGIN_PORT,
  RECORDS,
  RESOLVER,
  TCP_PORTS,
  UDP_PORTS,
} from './topology.mjs';

const [certificate, key] = process.argv.slice(2).map((path) => readFileSync(path));
const log = (entry) => console.log(JSON.stringify(entry));

const PAGE = `<!doctype html><title>target</title><h1>Evidgate spike target</h1>
<button onclick="fetch('/answer').then((r) => r.text()).then((t) => { answer.textContent = t; })">Ask</button>
<p id="answer"></p>`;

function origin(label, request, response) {
  log({ sink: label, port: ORIGIN_PORT, proto: 'https', path: request.url });
  if (request.url === '/redirect' || request.url === '/redirect6') {
    const host = request.url === '/redirect' ? 'forbidden.test' : 'forbidden6.test';
    response.writeHead(302, { location: `https://${host}:${ORIGIN_PORT}/` }).end();
    return;
  }
  response.writeHead(200, { 'content-type': 'text/html' });
  response.end(request.url === '/answer' ? 'forty-two' : PAGE);
}

function parseName(packet) {
  const labels = [];
  let at = 12;
  while (packet[at] !== 0) {
    labels.push(packet.toString('ascii', at + 1, at + 1 + packet[at]));
    at += 1 + packet[at];
  }
  return { name: labels.join('.').toLowerCase(), type: packet.readUInt16BE(at + 1), end: at + 5 };
}

function addressBytes(address) {
  if (net.isIPv4(address)) return Buffer.from(address.split('.').map(Number));
  const [head, tail = ''] = address.split('::');
  const left = head.split(':').filter(Boolean);
  const right = tail.split(':').filter(Boolean);
  const groups = [...left, ...Array(8 - left.length - right.length).fill('0'), ...right];
  return Buffer.from(groups.map((group) => group.padStart(4, '0')).join(''), 'hex');
}

const asked = new Map();

function answer(packet) {
  const { name, type, end } = parseName(packet);
  const answers = RECORDS[name] ?? [];
  const wanted = answers.filter((a) => (net.isIPv4(a) ? type === 1 : type === 28));
  let address;
  if (wanted.length > 0) {
    const count = asked.get(name) ?? 0;
    asked.set(name, count + 1);
    address = wanted[Math.min(count, wanted.length - 1)];
    log({ dns: name, type, answered: address });
  }
  const header = Buffer.from(packet.subarray(0, end));
  header.writeUInt16BE(0x8180, 2);
  header.writeUInt16BE(address ? 1 : 0, 6);
  header.fill(0, 8, 12);
  if (!address) return header;
  const data = addressBytes(address);
  const record = Buffer.from([0xc0, 0x0c, 0, type, 0, 1, 0, 0, 0, 0, 0, data.length]);
  return Buffer.concat([header, record, data]);
}

const [resolverHost, resolverPort] = RESOLVER.split(':');
const resolver = dgram.createSocket('udp4');
resolver.on('message', (packet, from) => resolver.send(answer(packet), from.port, from.address));
resolver.bind(Number(resolverPort), resolverHost);

const originAddresses = [ADDRESSES.origin4, ADDRESSES.origin6];
const listening = [];
for (const [label, address] of Object.entries(ADDRESSES)) {
  for (const port of TCP_PORTS) {
    const isOrigin = port === ORIGIN_PORT && originAddresses.includes(address);
    const server = isOrigin
      ? https.createServer({ cert: certificate, key }, (request, response) =>
          origin(label, request, response),
        )
      : net.createServer((socket) => {
          log({ sink: label, port, proto: 'tcp', from: socket.remoteAddress });
          socket.on('error', () => socket.destroy());
          socket.end('sink\n');
        });
    listening.push(new Promise((ready) => server.listen({ port, host: address }, ready)));
  }
  for (const port of UDP_PORTS) {
    const socket = dgram.createSocket(net.isIPv4(address) ? 'udp4' : 'udp6');
    socket.on('message', (_message, from) => {
      log({ sink: label, port, proto: 'udp', from: from.address });
      socket.send('sink', from.port, from.address);
    });
    listening.push(new Promise((ready) => socket.bind(port, address, ready)));
  }
}
// A name server on the gateway itself, which only the input rule keeps the guest from.
const gateway = dgram.createSocket('udp4');
gateway.on('message', (_message, from) => {
  log({ sink: 'gateway4', port: 53, proto: 'udp', from: from.address });
  gateway.send('sink', from.port, from.address);
});
listening.push(new Promise((ready) => gateway.bind(53, GATEWAY4, ready)));
await Promise.all(listening);
log({ ready: listening.length });
