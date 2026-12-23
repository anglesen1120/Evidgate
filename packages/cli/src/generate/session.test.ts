// Real-Chromium exploration session guarantees: every redirect hop, subresource, iframe,
// popup, WebSocket and service worker stays inside the approved origins, and a refused
// main-frame navigation ends the session with origin_not_allowed.
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { createServer as createNetServer, type Socket } from 'node:net';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import type { AddressInfo } from 'node:net';

import { afterEach, describe, expect, it, vi } from 'vitest';

import { CliError } from '../errors.js';
import { startFixtureApp, type FixtureApp } from './fixtureApp.testing.js';
import { html, openSession, testPlaywright } from './session.testing.js';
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

async function startApp(routes: Parameters<typeof startFixtureApp>[0]): Promise<FixtureApp> {
  const app = await startFixtureApp(routes);
  cleanups.push(() => app.close());
  return app;
}

async function waitForRefusal(session: ExplorationSession): Promise<void> {
  await vi.waitFor(
    () => {
      expect(session.takeRefusal()).toBe(true);
    },
    { timeout: 5000 },
  );
}

async function expectCliCode(promise: Promise<unknown>, code: string): Promise<CliError> {
  try {
    await promise;
  } catch (error) {
    expect(error).toBeInstanceOf(CliError);
    const cli = error as CliError;
    expect(cli.code).toBe(code);
    return cli;
  }
  throw new Error(`expected CliError ${code}`);
}

interface RawServer {
  readonly port: number;
  readonly sockets: Socket[];
  readonly connections: () => number;
}

async function startRawServer(): Promise<RawServer> {
  const sockets: Socket[] = [];
  const server = createNetServer((socket) => {
    sockets.push(socket);
    socket.on('data', () => undefined);
    socket.on('error', () => undefined);
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  cleanups.push(async () => {
    for (const socket of sockets) {
      socket.destroy();
    }
    await new Promise<void>((resolve) => server.close(() => resolve()));
  });
  return {
    port: (server.address() as AddressInfo).port,
    sockets,
    connections: () => sockets.length,
  };
}

async function seedFile(name: string, content: string): Promise<string> {
  const directory = await mkdtemp(join(tmpdir(), 'evidgate-session-seed-'));
  cleanups.push(() => rm(directory, { recursive: true, force: true }));
  const path = join(directory, name);
  await writeFile(path, content);
  return path;
}

describe('exploration session origin guarantees', () => {
  it('navigates a same-origin page and loads its same-origin subresource', async () => {
    const app = await startApp({
      '/': html('<img src="/asset.png">'),
      '/asset.png': 'png',
    });
    const session = trackSession(await openSession(app.origin));
    await session.goto('/');
    expect(await session.page.title()).toBe('');
    expect(app.seen).toEqual(['/', '/asset.png']);
    expect(session.takeRefusal()).toBe(false);
  });

  it('refuses a main-frame redirect to another origin without contacting it', async () => {
    const other = await startApp({ '/': html('other') });
    const app = await startApp({
      '/': html('start'),
      '/to-other': (request, response) => {
        response.writeHead(302, { location: `${other.origin}/landed` }).end();
      },
    });
    const session = trackSession(await openSession(app.origin));
    await expectCliCode(session.goto('/to-other'), 'origin_not_allowed');
    expect(other.seen).toEqual([]);
    expect(session.takeRefusal()).toBe(true);
  });

  it('refuses a script main-frame navigation to another origin', async () => {
    const other = await startApp({ '/': html('other') });
    const app = await startApp({
      '/': html('start'),
      '/jump': html(`<script>location.href = '${other.origin}/jumped';</script>`),
    });
    const session = trackSession(await openSession(app.origin));
    await expectCliCode(session.goto('/jump'), 'origin_not_allowed');
    expect(other.seen).toEqual([]);
  });

  it('refuses an off-origin subresource, reports one refusal, and keeps exploring', async () => {
    const other = await startApp({ '/': html('other') });
    const app = await startApp({
      '/': html(
        `<img src="${other.origin}/img.png"><script src="${other.origin}/x.js"></script><p>still here</p>`,
      ),
      '/next': html('<p>next</p>'),
    });
    const session = trackSession(await openSession(app.origin));
    await session.goto('/');
    expect(session.takeRefusal()).toBe(true);
    expect(session.takeRefusal()).toBe(false);
    expect(other.seen).toEqual([]);
    await session.goto('/next');
    expect(other.seen).toEqual([]);
  });

  it('refuses an off-origin iframe but loads the rest of the page', async () => {
    const other = await startApp({ '/': html('other') });
    const app = await startApp({
      '/': html(`<h1>frame host</h1><iframe src="${other.origin}/"></iframe>`),
    });
    const session = trackSession(await openSession(app.origin));
    await session.goto('/');
    expect(session.takeRefusal()).toBe(true);
    expect(other.seen).toEqual([]);
    expect(await session.page.locator('h1').textContent()).toBe('frame host');
  });

  it('refuses an off-origin popup and does not load it', async () => {
    const other = await startApp({ '/': html('other') });
    const app = await startApp({
      '/': html(`<button id="open" onclick="window.open('${other.origin}/popup')">open</button>`),
    });
    const session = trackSession(await openSession(app.origin));
    await session.goto('/');
    await session.page.click('#open');
    await waitForRefusal(session);
    expect(other.seen).toEqual([]);
  });

  it('refuses a WebSocket connection to an unapproved origin', async () => {
    const wsServer = await startRawServer();
    const app = await startApp({
      '/': html(
        `<script>try { new WebSocket('ws://127.0.0.1:${wsServer.port}/ws').onerror = function () {}; } catch (e) {}</script>`,
      ),
    });
    const session = trackSession(await openSession(app.origin));
    await session.goto('/');
    await waitForRefusal(session);
    expect(wsServer.connections()).toBe(0);
  });

  it('connects a WebSocket to an approved origin (positive control)', async () => {
    const wsServer = await startRawServer();
    const wsOrigin = `http://127.0.0.1:${wsServer.port}`;
    const app = await startApp({
      '/': html(
        `<script>new WebSocket('ws://127.0.0.1:${wsServer.port}/ws').onerror = function () {};</script>`,
      ),
    });
    const session = trackSession(
      await openSession(app.origin, { allowedOrigins: [app.origin, wsOrigin] }),
    );
    await session.goto('/');
    await vi.waitFor(() => expect(wsServer.connections()).toBe(1), { timeout: 5000 });
    expect(session.takeRefusal()).toBe(false);
  });

  it('refuses an off-origin subresource redirect hop through the proxy', async () => {
    const other = await startApp({ '/': html('other') });
    const app = await startApp({
      '/': html('<img src="/redir-sub">'),
      '/redir-sub': (request, response) => {
        response.writeHead(302, { location: `${other.origin}/hop` }).end();
      },
    });
    const session = trackSession(await openSession(app.origin));
    await session.goto('/');
    await waitForRefusal(session);
    expect(other.seen).toEqual([]);
  });

  it('blocks service worker registration while a plain context would register it', async () => {
    const registerScript = `
      window.__sw = 'pending';
      navigator.serviceWorker.register('/sw.js').then(
        function () { window.__sw = 'ok'; },
        function () { window.__sw = 'error'; });`;
    const routes = {
      '/': html(`<script>${registerScript}</script>`),
      '/plain': html(`<script>${registerScript}</script>`),
      '/sw.js': (
        request: unknown,
        response: {
          writeHead(code: number, headers: Record<string, string>): unknown;
          end(body: string): unknown;
        },
      ) => {
        response.writeHead(200, { 'content-type': 'text/javascript; charset=utf-8' });
        response.end("self.addEventListener('install', function () {});\n");
      },
    };
    const app = await startApp(routes);
    const countRegistrations = (target: { evaluate(expression: string): Promise<unknown> }) =>
      target.evaluate(
        'navigator.serviceWorker.getRegistrations().then(function (rs) { return rs.length; })',
      );
    const playwright = await testPlaywright();
    const plain = await playwright.chromium.launch();
    try {
      const context = await plain.newContext();
      const page = await context.newPage();
      await page.goto(`${app.origin}/plain`);
      await vi.waitFor(
        async () => {
          expect(await countRegistrations(page)).toBe(1);
        },
        { timeout: 10000 },
      );
      await context.close();
    } finally {
      await plain.close();
    }
    expect(app.seen).toContain('/sw.js');
    const before = app.seen.length;
    const session = trackSession(await openSession(app.origin));
    await session.goto('/');
    await vi.waitFor(
      async () => {
        expect(await session.page.evaluate('window.__sw')).toBe('ok');
      },
      { timeout: 5000 },
    );
    expect(await countRegistrations(session.page)).toBe(0);
    expect(app.seen.slice(before)).not.toContain('/sw.js');
    expect(await session.page.evaluate('navigator.serviceWorker.controller === null')).toBe(true);
  }, 30000);
});

describe('exploration session seed', () => {
  it('runs the seed in the guarded context before the first goto', async () => {
    const app = await startApp({ '/': html('<p>seeded page</p>') });
    const seedPath = await seedFile(
      'seed.mjs',
      "export default async function (page) { await page.addInitScript(() => { window.__seeded = 'yes'; }); }\n",
    );
    const session = trackSession(await openSession(app.origin, { seedPath }));
    await session.goto('/');
    expect(await session.page.evaluate('window.__seeded')).toBe('yes');
  });

  it('refuses a missing seed with seed_unreadable', async () => {
    const app = await startApp({ '/': html('x') });
    const missing = join(tmpdir(), `evidgate-missing-seed-${Date.now()}.mjs`);
    await expectCliCode(openSession(app.origin, { seedPath: missing }), 'seed_unreadable');
    expect(app.seen).toEqual([]);
  });

  it('refuses an oversized seed with seed_unreadable before any request', async () => {
    const app = await startApp({ '/': html('x') });
    const seedPath = await seedFile(
      'big.mjs',
      `export default async function () {}\n// ${'x'.repeat(256 * 1024)}`,
    );
    await expectCliCode(openSession(app.origin, { seedPath }), 'seed_unreadable');
    expect(app.seen).toEqual([]);
  });

  it('reports a throwing seed as exploration_failed without its message', async () => {
    const app = await startApp({ '/': html('x') });
    const seedPath = await seedFile(
      'throws.mjs',
      "export default async function () { throw new Error('SEED_SECRET_VALUE'); }\n",
    );
    const error = await expectCliCode(openSession(app.origin, { seedPath }), 'exploration_failed');
    expect(error.message).not.toContain('SEED_SECRET_VALUE');
  });

  it('refuses a seed that navigates the main frame to another origin', async () => {
    const other = await startApp({ '/': html('other') });
    const app = await startApp({ '/': html('start') });
    const seedPath = await seedFile(
      'nav.mjs',
      `export default async function (page) { await page.goto('${other.origin}/from-seed'); }\n`,
    );
    await expectCliCode(openSession(app.origin, { seedPath }), 'origin_not_allowed');
    expect(other.seen).toEqual([]);
  });
});
