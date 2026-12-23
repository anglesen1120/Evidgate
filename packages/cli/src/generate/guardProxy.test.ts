// Guard proxy tests drive the proxy directly over loopback TCP, with a resolver that
// simulates rebinding: no browser is needed to prove every connection is checked.
import { request as httpRequest } from 'node:http';
import { Socket, connect, createServer } from 'node:net';

import { afterEach, describe, expect, it } from 'vitest';

import { startFixtureApp, type FixtureApp } from './fixtureApp.testing.js';
import { startGuardProxy, type GuardProxy } from './guardProxy.js';
import { createOriginPolicy, type Resolver } from './originPolicy.js';

const cleanups: (() => unknown)[] = [];

afterEach(async () => {
  while (cleanups.length > 0) {
    await cleanups.pop()?.();
  }
});

function track<T extends { close(): unknown }>(value: T): T {
  cleanups.push(() => value.close());
  return value;
}

function proxyPort(proxy: GuardProxy): number {
  return Number(new URL(proxy.server).port);
}

async function startProxy(
  allowedOrigins: readonly string[],
  resolver: Resolver = () => Promise.resolve([]),
): Promise<{ proxy: GuardProxy; refusals: () => number }> {
  const policy = createOriginPolicy({ allowedOrigins, resolver });
  await policy.start();
  let count = 0;
  const proxy = track(
    await startGuardProxy(policy, () => {
      count += 1;
    }),
  );
  return { proxy, refusals: () => count };
}

async function startApp(): Promise<FixtureApp> {
  return track(await startFixtureApp({ '/': '<h1>ok</h1>' }));
}

function plainGet(proxy: GuardProxy, absoluteUrl: string): Promise<number> {
  const url = new URL(absoluteUrl);
  return new Promise<number>((resolve, reject) => {
    const request = httpRequest(
      {
        host: '127.0.0.1',
        port: proxyPort(proxy),
        method: 'GET',
        path: absoluteUrl,
        headers: { host: url.host },
      },
      (response) => {
        response.resume();
        response.on('end', () => resolve(response.statusCode ?? 0));
      },
    );
    request.on('error', reject);
    request.end();
  });
}

interface RawResponse {
  readonly head: string;
  readonly body: string;
  readonly socket: Socket;
}

async function rawExchange(port: number, payload: string): Promise<string> {
  return new Promise<string>((resolve, reject) => {
    const socket = connect(port, '127.0.0.1');
    let data = '';
    socket.setTimeout(4000);
    socket.once('timeout', () => {
      socket.destroy();
      reject(new Error('raw exchange timed out'));
    });
    socket.on('data', (chunk: Buffer) => {
      data += chunk.toString('utf8');
    });
    socket.on('error', () => undefined);
    socket.on('close', () => {
      resolve(data);
    });
    socket.on('connect', () => socket.write(payload));
  });
}

async function connectTunnel(port: number, authority: string): Promise<RawResponse> {
  return new Promise<RawResponse>((resolve, reject) => {
    const socket = connect(port, '127.0.0.1');
    let data = '';
    socket.setTimeout(4000);
    socket.once('timeout', () => {
      socket.destroy();
      reject(new Error('CONNECT timed out'));
    });
    const onData = (chunk: Buffer): void => {
      data += chunk.toString('utf8');
      const end = data.indexOf('\r\n\r\n');
      if (end < 0) {
        return;
      }
      socket.setTimeout(0);
      socket.off('data', onData);
      resolve({
        head: data.slice(0, end),
        body: data.slice(end + 4),
        socket,
      });
    };
    socket.on('data', onData);
    socket.on('error', reject);
    socket.on('connect', () => {
      socket.write(`CONNECT ${authority} HTTP/1.1\r\nHost: ${authority}\r\n\r\n`);
    });
  });
}

async function restOfSocket(response: RawResponse): Promise<string> {
  let data = response.body;
  response.socket.setTimeout(3000);
  await new Promise<void>((resolve) => {
    response.socket.once('timeout', () => {
      response.socket.destroy();
      resolve();
    });
    response.socket.on('data', (chunk: Buffer) => {
      data += chunk.toString('utf8');
    });
    response.socket.on('close', () => {
      resolve();
    });
  });
  return data;
}

describe('guard proxy CONNECT tunnels', () => {
  it('tunnels an allowed authority to the validated IP and forwards bytes', async () => {
    const app = await startApp();
    const resolver: Resolver = () => Promise.resolve([]);
    const { proxy, refusals } = await startProxy([app.origin], resolver);
    const tunnel = await connectTunnel(proxyPort(proxy), new URL(app.origin).host);
    expect(tunnel.head).toContain('200');
    tunnel.socket.write(
      `GET / HTTP/1.1\r\nHost: ${new URL(app.origin).host}\r\nConnection: close\r\n\r\n`,
    );
    const response = await restOfSocket(tunnel);
    expect(response).toContain('200');
    expect(response).toContain('<h1>ok</h1>');
    expect(app.seen).toEqual(['/']);
    expect(refusals()).toBe(0);
  });

  it('refuses CONNECT to an approved host at a port outside the allowlist', async () => {
    const allowed = await startApp();
    const other = await startApp();
    const { proxy, refusals } = await startProxy([allowed.origin], () => Promise.resolve([]));
    const tunnel = await connectTunnel(proxyPort(proxy), new URL(other.origin).host);
    expect(tunnel.head).toContain('403');
    tunnel.socket.destroy();
    expect(other.seen).toEqual([]);
    expect(refusals()).toBe(1);
  });

  it('refuses CONNECT to a host outside the allowlist without reaching it', async () => {
    const allowed = await startApp();
    const other = await startApp();
    const { proxy, refusals } = await startProxy([allowed.origin], () => Promise.resolve([]));
    const tunnel = await connectTunnel(proxyPort(proxy), `127.0.0.2:${new URL(other.origin).port}`);
    expect(tunnel.head).toContain('403');
    tunnel.socket.destroy();
    expect(other.seen).toEqual([]);
    expect(refusals()).toBe(1);
  });

  it('refuses a rebinding host answering a blocked address, and allows it again when stable', async () => {
    const app = await startApp();
    let answer = '127.0.0.1';
    const resolver: Resolver = () => Promise.resolve([answer]);
    const origin = `http://pinned.test:${new URL(app.origin).port}`;
    const { proxy, refusals } = await startProxy([origin], resolver);
    answer = '169.254.169.254';
    const blocked = await connectTunnel(proxyPort(proxy), new URL(origin).host);
    expect(blocked.head).toContain('403');
    blocked.socket.destroy();
    expect(app.seen).toEqual([]);
    expect(refusals()).toBe(1);

    answer = '127.0.0.1';
    const allowed = await connectTunnel(proxyPort(proxy), new URL(origin).host);
    expect(allowed.head).toContain('200');
    allowed.socket.write(
      `GET / HTTP/1.1\r\nHost: ${new URL(origin).host}\r\nConnection: close\r\n\r\n`,
    );
    const response = await restOfSocket(allowed);
    expect(response).toContain('<h1>ok</h1>');
    expect(app.seen).toEqual(['/']);
    expect(refusals()).toBe(1);
  });

  it('refuses a rebinding host answering another pinned class', async () => {
    const app = await startApp();
    let answer = '127.0.0.1';
    const origin = `http://pinned.test:${new URL(app.origin).port}`;
    const { proxy, refusals } = await startProxy([origin], () => Promise.resolve([answer]));
    answer = '10.0.0.9';
    const tunnel = await connectTunnel(proxyPort(proxy), new URL(origin).host);
    expect(tunnel.head).toContain('403');
    tunnel.socket.destroy();
    expect(app.seen).toEqual([]);
    expect(refusals()).toBe(1);
  });

  it('falls back to the next validated address when the first refuses the connection', async () => {
    const app = await startApp();
    const port = new URL(app.origin).port;
    const origin = `http://localhost:${port}`;
    const resolver: Resolver = () => Promise.resolve(['::1', '127.0.0.1']);
    const { proxy, refusals } = await startProxy([origin], resolver);
    const tunnel = await connectTunnel(proxyPort(proxy), `localhost:${port}`);
    expect(tunnel.head).toContain('200');
    tunnel.socket.write(`GET / HTTP/1.1\r\nHost: localhost:${port}\r\nConnection: close\r\n\r\n`);
    const response = await restOfSocket(tunnel);
    expect(response).toContain('<h1>ok</h1>');
    expect(app.seen).toEqual(['/']);
    expect(refusals()).toBe(0);
  });

  it('moves on from an address that never answers while another remains', async () => {
    const app = await startApp();
    const port = new URL(app.origin).port;
    const policy = createOriginPolicy({
      allowedOrigins: [`http://localhost:${port}`],
      resolver: () => Promise.resolve(['::1', '127.0.0.1']),
    });
    await policy.start();
    const hanging: Socket[] = [];
    const proxy = track(
      await startGuardProxy(policy, () => undefined, {
        attemptTimeoutMs: 150,
        // The first address is a socket that never connects, like a black-holed route.
        connect: ((options: { host: string; port: number }) => {
          if (options.host === '::1') {
            const stuck = new Socket();
            hanging.push(stuck);
            return stuck;
          }
          return connect(options);
        }) as typeof connect,
      }),
    );
    const tunnel = await connectTunnel(proxyPort(proxy), `localhost:${port}`);
    expect(tunnel.head).toContain('200');
    expect(hanging).toHaveLength(1);
    expect(hanging[0]?.destroyed).toBe(true);
    tunnel.socket.destroy();
  });

  it('refuses CONNECT to a metadata IP even when DNS would answer it', async () => {
    const { proxy, refusals } = await startProxy(['http://127.0.0.1:1'], () =>
      Promise.resolve(['169.254.169.254']),
    );
    const tunnel = await connectTunnel(proxyPort(proxy), '169.254.169.254:80');
    expect(tunnel.head).toContain('403');
    tunnel.socket.destroy();
    expect(refusals()).toBe(1);
  });
});

describe('guard proxy plain HTTP forwarding', () => {
  it('forwards an allowed absolute URL preserving the Host header', async () => {
    const app = track(
      await startFixtureApp({
        '/echo-host': (request, response) => {
          response.writeHead(200, { 'content-type': 'text/plain' });
          response.end(request.headers.host ?? '');
        },
      }),
    );
    const { proxy, refusals } = await startProxy([app.origin], () => Promise.resolve([]));
    const status = await plainGet(proxy, `${app.origin}/echo-host`);
    expect(status).toBe(200);
    expect(app.seen).toEqual(['/echo-host']);
    expect(refusals()).toBe(0);
  });

  it('refuses an absolute URL to another origin on the same approved host', async () => {
    const allowed = await startApp();
    const other = await startApp();
    const { proxy, refusals } = await startProxy([allowed.origin], () => Promise.resolve([]));
    expect(await plainGet(proxy, `${other.origin}/`)).toBe(403);
    expect(other.seen).toEqual([]);
    expect(refusals()).toBe(1);
  });

  it('refuses an absolute URL to a metadata or private address without connecting', async () => {
    const allowed = await startApp();
    const { proxy, refusals } = await startProxy([allowed.origin], () => Promise.resolve([]));
    expect(await plainGet(proxy, 'http://169.254.169.254/latest/meta-data/')).toBe(403);
    expect(await plainGet(proxy, 'http://10.0.0.1/')).toBe(403);
    expect(refusals()).toBe(2);
  });

  it('refuses a scheme other than plain http on the proxy', async () => {
    const allowed = await startApp();
    const { proxy, refusals } = await startProxy([allowed.origin], () => Promise.resolve([]));
    expect(await plainGet(proxy, 'http://unapproved.test/')).toBe(403);
    expect(refusals()).toBe(1);
  });

  it('falls back to the next validated address for plain HTTP when the first refuses', async () => {
    const app = await startApp();
    const port = new URL(app.origin).port;
    const origin = `http://localhost:${port}`;
    const resolver: Resolver = () => Promise.resolve(['::1', '127.0.0.1']);
    const { proxy, refusals } = await startProxy([origin], resolver);
    expect(await plainGet(proxy, `${origin}/`)).toBe(200);
    expect(app.seen).toEqual(['/']);
    expect(refusals()).toBe(0);
  });

  it('answers 502 when every validated address refuses the connection', async () => {
    const closed = await startFixtureApp({});
    const port = new URL(closed.origin).port;
    await closed.close();
    const origin = `http://localhost:${port}`;
    const resolver: Resolver = () => Promise.resolve(['::1', '127.0.0.1']);
    const { proxy, refusals } = await startProxy([origin], resolver);
    expect(await plainGet(proxy, `${origin}/`)).toBe(502);
    expect(refusals()).toBe(0);
  });
});

describe('guard proxy upgrade tunnels', () => {
  async function echoServer(): Promise<{
    port: number;
    received: string[];
    close(): Promise<void>;
  }> {
    const received: string[] = [];
    const server = createServer((socket) => {
      socket.on('data', (chunk: Buffer) => {
        received.push(chunk.toString('utf8'));
        socket.end(
          'HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n\r\n',
        );
      });
    });
    await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
    const port = (server.address() as { port: number }).port;
    const wrapped = track({
      close: () => new Promise<void>((resolve) => server.close(() => resolve())),
    });
    return { port, received, close: wrapped.close };
  }

  it('rewrites an allowed plain-WebSocket upgrade to origin form and tunnels it', async () => {
    const upstream = await echoServer();
    const origin = `http://127.0.0.1:${upstream.port}`;
    const { proxy, refusals } = await startProxy([origin], () => Promise.resolve([]));
    const response = await rawExchange(
      proxyPort(proxy),
      `GET ${origin}/ws HTTP/1.1\r\nHost: 127.0.0.1:${upstream.port}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n\r\n`,
    );
    expect(response).toContain('101 Switching Protocols');
    expect(upstream.received.join('')).toContain('GET /ws HTTP/1.1');
    expect(refusals()).toBe(0);
  });

  it('refuses an upgrade to an origin outside the allowlist', async () => {
    const allowed = await startApp();
    const upstream = await echoServer();
    const origin = `http://127.0.0.1:${upstream.port}`;
    const { proxy, refusals } = await startProxy([allowed.origin], () => Promise.resolve([]));
    const response = await rawExchange(
      proxyPort(proxy),
      `GET ${origin}/ws HTTP/1.1\r\nHost: 127.0.0.1:${upstream.port}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n\r\n`,
    );
    expect(response).toContain('403');
    expect(upstream.received).toEqual([]);
    expect(refusals()).toBe(1);
  });
});

describe('guard proxy close', () => {
  it('closes open tunnels and stops listening', async () => {
    const app = await startApp();
    const { proxy } = await startProxy([app.origin], () => Promise.resolve([]));
    const tunnel = await connectTunnel(proxyPort(proxy), new URL(app.origin).host);
    expect(tunnel.head).toContain('200');
    const closed = new Promise<void>((resolve) => tunnel.socket.on('close', () => resolve()));
    const port = proxyPort(proxy);
    await proxy.close();
    await closed;
    const refused = await rawExchange(
      port,
      `CONNECT ${new URL(app.origin).host} HTTP/1.1\r\nHost: x\r\n\r\n`,
    ).catch(() => '');
    expect(refused).not.toContain('200');
  });
});
