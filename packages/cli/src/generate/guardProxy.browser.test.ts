// A real Chromium session against a fixture server: a subresource at the approved
// host:port but another scheme must be refused by the context route layer before any
// connection is made, because the proxy alone only distinguishes host:port.
import { createServer } from 'node:http';
import type { AddressInfo } from 'node:net';

import { afterEach, describe, expect, it } from 'vitest';

import { html, openSession } from './session.testing.js';
import type { ExplorationSession } from './types.js';

const cleanups: (() => Promise<void>)[] = [];

afterEach(async () => {
  while (cleanups.length > 0) {
    await cleanups.pop()?.();
  }
});

function trackSession(session: ExplorationSession): ExplorationSession {
  cleanups.push(() => session.close());
  return session;
}

interface SchemeTrap {
  readonly port: number;
  readonly tlsHandshakes: () => number;
}

// Serves the approved http page and counts any connection that opens with a TLS
// record header, which is what an https subresource to this port would send.
async function startSchemeTrap(): Promise<SchemeTrap> {
  let handshakes = 0;
  const server = createServer((request, response) => {
    if (request.url === '/') {
      const url = request.headers.host ?? '';
      response
        .writeHead(200, { 'content-type': 'text/html; charset=utf-8' })
        .end(html(`<img src="https://${url}/asset.png"><p>still here</p>`));
      return;
    }
    response.writeHead(404).end();
  });
  server.on('connection', (socket) => {
    socket.once('data', (chunk: Buffer) => {
      if (chunk[0] === 0x16) {
        handshakes += 1;
      }
    });
    socket.on('error', () => undefined);
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  cleanups.push(
    () =>
      new Promise<void>((resolve) => {
        server.closeAllConnections();
        server.close(() => resolve());
      }),
  );
  return {
    port: (server.address() as AddressInfo).port,
    tlsHandshakes: () => handshakes,
  };
}

describe('guarded session scheme enforcement', () => {
  it('refuses an https subresource at the approved host:port without connecting to it', async () => {
    const trap = await startSchemeTrap();
    const origin = `http://127.0.0.1:${trap.port}`;
    const session = trackSession(await openSession(origin));
    await session.goto('/');
    expect(trap.tlsHandshakes()).toBe(0);
    expect(session.takeRefusal()).toBe(true);
    expect(session.takeRefusal()).toBe(false);
    expect(await session.page.locator('p').textContent()).toBe('still here');
  }, 30000);
});
