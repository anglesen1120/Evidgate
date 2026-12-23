// Exploration caps and clean shutdown: pages (navigations + popups), wall-clock seconds and
// DOM bytes each end the session with exploration_failed, and close leaves no storage on disk.
import { mkdtemp, readdir, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, describe, expect, it, vi } from 'vitest';

import { CliError } from '../errors.js';
import { startFixtureApp, type FixtureApp } from './fixtureApp.testing.js';
import { html, openSession } from './session.testing.js';
import type { ExplorationCaps, ExplorationSession } from './types.js';

const cleanups: (() => unknown)[] = [];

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

function caps(overrides: Partial<ExplorationCaps>): ExplorationCaps {
  return { pages: 50, steps: 500, seconds: 30, dom_bytes: 4_000_000, ...overrides };
}

async function expectCapError(
  promise: Promise<unknown>,
  cap: keyof ExplorationCaps,
): Promise<CliError> {
  try {
    await promise;
  } catch (error) {
    expect(error).toBeInstanceOf(CliError);
    const cli = error as CliError;
    expect(cli.code).toBe('exploration_failed');
    expect(cli.message).toContain(cap);
    return cli;
  }
  throw new Error(`expected exploration_failed (${cap})`);
}

describe('exploration caps', () => {
  it('counts every main-frame navigation against caps.pages', async () => {
    const app = await startApp({ '/': html('<p>one</p>') });
    const session = trackSession(await openSession(app.origin, { caps: caps({ pages: 2 }) }));
    await session.goto('/');
    await session.goto('/');
    await expectCapError(session.goto('/'), 'pages');
    expect(app.seen).toEqual(['/', '/']);
  });

  it('counts popups against caps.pages and reports at checkpoint', async () => {
    const app = await startApp({
      '/': html(`<button id="open" onclick="window.open('/popup')">open</button>`),
      '/popup': html('<p>popup</p>'),
    });
    const session = trackSession(await openSession(app.origin, { caps: caps({ pages: 1 }) }));
    await session.goto('/');
    await session.page.click('#open');
    await vi.waitFor(() => {
      expect(session.page.context().pages().length).toBeGreaterThan(1);
    });
    await expectCapError(session.checkpoint(), 'pages');
  });

  it('refuses the first navigation when no wall-clock time is left', async () => {
    const app = await startApp({ '/': html('<p>one</p>') });
    const session = trackSession(await openSession(app.origin, { caps: caps({ seconds: 0 }) }));
    await expectCapError(session.goto('/'), 'seconds');
    expect(app.seen).toEqual([]);
  });

  it('ends a navigation that exceeds the wall-clock cap', async () => {
    const app = await startApp({
      '/': html('<p>one</p>'),
      '/slow': () => undefined,
    });
    const session = trackSession(await openSession(app.origin, { caps: caps({ seconds: 1 }) }));
    await expectCapError(session.goto('/slow'), 'seconds');
  });

  it('ends a checkpoint that outlives the wall-clock cap', async () => {
    const app = await startApp({ '/': html('<p>one</p>') });
    const session = trackSession(await openSession(app.origin, { caps: caps({ seconds: 1 }) }));
    await session.goto('/');
    // Wall-clock behaviour under test: let the session's 1 s budget actually elapse.
    await session.page.evaluate('new Promise(function (r) { setTimeout(r, 1100); })');
    await expectCapError(session.checkpoint(), 'seconds');
  });

  it('allows DOM content up to caps.dom_bytes and refuses one byte over', async () => {
    const app = await startApp({ '/': html('<p>measured</p>') });
    const measured = trackSession(await openSession(app.origin));
    await measured.goto('/');
    const bytes = Buffer.byteLength(await measured.page.content(), 'utf8');
    await measured.close();
    const exact = trackSession(await openSession(app.origin, { caps: caps({ dom_bytes: bytes }) }));
    await exact.goto('/');
    await exact.close();
    const under = trackSession(
      await openSession(app.origin, { caps: caps({ dom_bytes: bytes - 1 }) }),
    );
    await expectCapError(under.goto('/'), 'dom_bytes');
  });

  it('refuses a DOM that grows past caps.dom_bytes before checkpoint returns', async () => {
    const app = await startApp({ '/': html('<p>small</p>') });
    const session = trackSession(await openSession(app.origin, { caps: caps({ dom_bytes: 200 }) }));
    await session.goto('/');
    await session.page.evaluate(
      "document.body.appendChild(document.createElement('div')).textContent = 'x'.repeat(500)",
    );
    await expectCapError(session.checkpoint(), 'dom_bytes');
  });
});

describe('exploration session shutdown', () => {
  it('close is idempotent, keeps no profile files and carries no cookie into a later session', async () => {
    const app = await startApp({ '/': html('<p>cookie page</p>') });
    const isolatedTmp = await mkdtemp(join(tmpdir(), 'evidgate-session-tmp-'));
    cleanups.push(() => rm(isolatedTmp, { recursive: true, force: true }));
    const previousTmp = process.env.TMPDIR;
    process.env.TMPDIR = isolatedTmp;
    cleanups.push(() => {
      if (previousTmp === undefined) {
        delete process.env.TMPDIR;
      } else {
        process.env.TMPDIR = previousTmp;
      }
    });
    const session = await openSession(app.origin);
    await session.goto('/');
    await session.page.evaluate(
      "document.cookie = 'session_marker=kept; path=/'; localStorage.setItem('k', 'v');",
    );
    expect(await session.page.evaluate('document.cookie')).toContain('session_marker=kept');
    await session.close();
    await session.close();

    const leftover = (await readdir(isolatedTmp)).filter((name) => name.includes('playwright'));
    expect(leftover).toEqual([]);

    const later = await openSession(app.origin);
    try {
      await later.goto('/');
      expect(await later.page.evaluate('document.cookie')).toBe('');
    } finally {
      await later.close();
    }
  });
});
