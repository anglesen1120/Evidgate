// One bounded, origin-guarded exploration session: a headless Chromium whose every
// connection goes through the local guard proxy, plus context-level routing that refuses
// unapproved schemes and origins (including WebSockets) before the network stack sees them.
import type { Browser, BrowserContext, Page, Request, Route } from '@playwright/test';

import { CliError } from '../errors.js';
import { startGuardProxy, type GuardProxy } from './guardProxy.js';
import { createOriginPolicy, type OriginPolicy, type Resolver } from './originPolicy.js';
import type { Playwright } from './playwrightHost.js';
import { loadSeed, type SeedFunction } from './seed.js';
import { asCliError, capError, createDeadline, type Deadline } from './sessionDeadline.js';
import type { ExplorationCaps, ExplorationSession } from './types.js';

export interface ExplorationSessionOptions {
  readonly playwright: Playwright;
  readonly baseUrl: string;
  readonly allowedOrigins: readonly string[];
  readonly caps: ExplorationCaps;
  /** Optional local seed module run on the page before the first `goto`. */
  readonly seedPath?: string;
  /** Test seam: replaces the system resolver the origin policy pins. */
  readonly resolver?: Resolver;
}

function originError(): CliError {
  return new CliError('the page tried to reach an origin outside the approved environment', {
    code: 'origin_not_allowed',
  });
}

/** Resolves a step path (`''` for the base URL, else origin-relative) to an absolute URL. */
function resolveTarget(baseUrl: string, path: string): string {
  if (path === '') {
    return baseUrl;
  }
  if (!path.startsWith('/')) {
    throw new CliError('a step path must be empty or start with /', { code: 'exploration_failed' });
  }
  try {
    return new URL(path, baseUrl).href;
  } catch {
    throw new CliError('the base URL cannot resolve a step path', { code: 'exploration_failed' });
  }
}

interface SessionState {
  readonly policy: OriginPolicy;
  readonly caps: ExplorationCaps;
  readonly baseUrl: string;
  readonly startedAt: number;
  deadline: Deadline;
  fatal: CliError | undefined;
  refused: boolean;
  /** Committed main-frame documents plus popups. */
  pages: number;
}

function elapsedMs(state: SessionState): number {
  return Date.now() - state.startedAt;
}

function throwIfFatal(state: SessionState): void {
  if (state.fatal !== undefined) {
    throw state.fatal;
  }
}

function throwIfOverPages(state: SessionState): void {
  if (state.pages > state.caps.pages) {
    throw capError('pages');
  }
}

function throwIfOverSeconds(state: SessionState): void {
  if (elapsedMs(state) >= state.caps.seconds * 1000) {
    throw capError('seconds');
  }
}

function recordFatal(state: SessionState): void {
  state.fatal ??= originError();
}

/** Marks a disallowed request; a navigation of the session's own main frame is fatal. */
function refuseRequest(state: SessionState, page: Page, request: Request): boolean {
  let isMainFrameNavigation = false;
  try {
    isMainFrameNavigation = request.isNavigationRequest() && request.frame() === page.mainFrame();
  } catch {
    // A worker request has no frame; it is refused like any other off-origin request.
  }
  if (isMainFrameNavigation) {
    recordFatal(state);
  }
  state.refused = true;
  return isMainFrameNavigation;
}

async function checkDomBytes(state: SessionState, page: Page): Promise<void> {
  const html = await page.content();
  if (Buffer.byteLength(html, 'utf8') > state.caps.dom_bytes) {
    throw capError('dom_bytes');
  }
}

async function attachGuards(
  state: SessionState,
  context: BrowserContext,
  page: Page,
): Promise<void> {
  const { policy } = state;
  await context.route('**/*', async (route: Route) => {
    if (policy.allowsUrl(route.request().url())) {
      await route.continue().catch(() => undefined);
      return;
    }
    refuseRequest(state, page, route.request());
    await route.abort('blockedbyclient').catch(() => undefined);
  });
  await context.routeWebSocket(
    (url) => !policy.allowsUrl(url.href),
    (socket) => {
      state.refused = true;
      socket.close().catch(() => undefined);
    },
  );
  context.on('request', (request) => {
    // Redirect hops reach the browser without passing through `route`; the proxy refuses
    // them, and this listener and the post-navigation URL check classify a main-frame hop.
    if (!request.isNavigationRequest()) {
      return;
    }
    try {
      if (request.frame() === page.mainFrame() && !policy.allowsUrl(request.url())) {
        recordFatal(state);
      }
    } catch {
      // See refuseRequest: no frame means no main-frame navigation.
    }
  });
  page.on('framenavigated', (frame) => {
    if (frame !== page.mainFrame()) {
      return;
    }
    const url = frame.url();
    if (url !== 'about:blank' && !policy.allowsUrl(url)) {
      recordFatal(state);
    }
  });
}

function assertOnAllowedPage(state: SessionState, page: Page): void {
  const url = page.url();
  if (url !== 'about:blank' && !state.policy.allowsUrl(url)) {
    recordFatal(state);
  }
  throwIfFatal(state);
}

/** The navigation timeout is always the remaining wall-clock budget. */
function assertNotTimedOut(state: SessionState, error: unknown): void {
  if (error instanceof Error && error.name === 'TimeoutError') {
    throw capError('seconds');
  }
  throwIfOverSeconds(state);
}

/**
 * Counts every committed main-frame document (click- or script-driven, redirects included)
 * against caps.pages. Browser-level `framenavigated` also fires for history changes, so the
 * document commit event from CDP is used; same-document navigations never reach it.
 */
async function countCommittedNavigations(
  state: SessionState,
  context: BrowserContext,
  page: Page,
): Promise<void> {
  const cdp = await context.newCDPSession(page);
  await cdp.send('Page.enable');
  cdp.on('Page.frameNavigated', (event: { frame: { url: string; parentId?: string } }) => {
    if (event.frame.parentId !== undefined || event.frame.url === 'about:blank') {
      return;
    }
    state.pages += 1;
  });
}

class Session implements ExplorationSession {
  readonly page: Page;
  readonly #state: SessionState;
  readonly #shutdown: () => Promise<void>;

  constructor(state: SessionState, page: Page, shutdown: () => Promise<void>) {
    this.#state = state;
    this.page = page;
    this.#shutdown = shutdown;
  }

  async goto(path: string): Promise<void> {
    const state = this.#state;
    throwIfFatal(state);
    const target = resolveTarget(state.baseUrl, path);
    if (!state.policy.allowsUrl(target)) {
      throw originError();
    }
    if (state.pages >= state.caps.pages) {
      throw capError('pages');
    }
    try {
      await state.deadline.run(() => this.#navigate(target));
    } catch (error) {
      throw asCliError(error);
    }
  }

  async #navigate(target: string): Promise<void> {
    const state = this.#state;
    throwIfOverPages(state);
    try {
      await this.page.goto(target, { timeout: state.deadline.remainingMs(), waitUntil: 'load' });
    } catch (error) {
      throwIfFatal(state);
      assertOnAllowedPage(state, this.page);
      assertNotTimedOut(state, error);
      throw new CliError('the page navigation failed', { code: 'exploration_failed' });
    }
    throwIfFatal(state);
    assertOnAllowedPage(state, this.page);
    throwIfOverPages(state);
    await checkDomBytes(state, this.page);
  }

  async checkpoint(): Promise<void> {
    try {
      await this.#state.deadline.run(() => this.#checkpoint());
    } catch (error) {
      throw asCliError(error);
    }
  }

  async #checkpoint(): Promise<void> {
    const state = this.#state;
    throwIfFatal(state);
    throwIfOverPages(state);
    try {
      await this.page.waitForLoadState('networkidle', { timeout: state.deadline.remainingMs() });
    } catch (error) {
      throwIfFatal(state);
      assertOnAllowedPage(state, this.page);
      assertNotTimedOut(state, error);
    }
    throwIfFatal(state);
    assertOnAllowedPage(state, this.page);
    // A document that committed while the page was settling counts against the cap too.
    throwIfOverPages(state);
    await checkDomBytes(state, this.page);
  }

  remainingMs(): number {
    return this.#state.deadline.remainingMs();
  }

  withinDeadline<T>(work: () => Promise<T>): Promise<T> {
    return this.#state.deadline.run(work);
  }

  takeRefusal(): boolean {
    const seen = this.#state.refused;
    this.#state.refused = false;
    return seen;
  }

  close(): Promise<void> {
    return this.#shutdown();
  }
}

/**
 * One idempotent teardown: context, browser, then the guard proxy. A failed open, a normal
 * close and the seconds deadline all share it, so closing twice cannot double-close anything.
 */
function createShutdown(
  parts: () => {
    readonly proxy: GuardProxy | undefined;
    readonly browser: Browser | undefined;
    readonly context: BrowserContext | undefined;
  },
): () => Promise<void> {
  let closing: Promise<void> | undefined;
  return () => {
    closing ??= (async () => {
      const { proxy, browser, context } = parts();
      try {
        await context?.close();
      } catch {
        // Closing a failed context is best effort; the browser and proxy close below.
      }
      try {
        await browser?.close();
      } catch {
        // Same: the guard proxy is torn down regardless.
      }
      try {
        await proxy?.close();
      } catch {
        // Best-effort cleanup after a failed open.
      }
    })();
    return closing;
  };
}

async function runSeed(state: SessionState, page: Page, seed: SeedFunction): Promise<void> {
  let failure: unknown;
  try {
    await seed(page);
  } catch (error) {
    failure = error;
  }
  // An off-origin navigation aborted during the seed is an origin refusal, not a generic
  // seed failure; the page may already have left the origins without throwing.
  assertOnAllowedPage(state, page);
  if (failure === undefined) {
    return;
  }
  if (failure instanceof CliError) {
    throw failure;
  }
  throw new CliError('the seed script did not complete', { code: 'exploration_failed' });
}

/**
 * Opens a guarded exploration session. All origins are pinned once before a browser
 * starts; the caller must `close()` it. Any failure during open closes what was opened.
 */
export async function openExplorationSession(
  options: ExplorationSessionOptions,
): Promise<ExplorationSession> {
  const policy = createOriginPolicy({
    allowedOrigins: options.allowedOrigins,
    ...(options.resolver === undefined ? {} : { resolver: options.resolver }),
  });
  if (!policy.allowsUrl(options.baseUrl)) {
    throw originError();
  }
  await policy.start();
  const seed = options.seedPath === undefined ? undefined : await loadSeed(options.seedPath);
  let proxy: GuardProxy | undefined;
  let browser: Browser | undefined;
  let context: BrowserContext | undefined;
  const shutdown = createShutdown(() => ({ proxy, browser, context }));
  const state: SessionState = {
    policy,
    caps: options.caps,
    baseUrl: options.baseUrl,
    startedAt: Date.now(),
    deadline: createDeadline(Date.now(), options.caps.seconds, shutdown),
    fatal: undefined,
    refused: false,
    pages: 0,
  };
  try {
    proxy = await startGuardProxy(policy, () => {
      state.refused = true;
    });
    try {
      browser = await options.playwright.chromium.launch({
        headless: true,
        proxy: { server: proxy.server, bypass: '<-loopback>' },
        args: ['--force-webrtc-ip-handling-policy=disable_non_proxied_udp'],
      });
    } catch {
      throw new CliError('headless Chromium could not be launched', { code: 'exploration_failed' });
    }
    context = await browser.newContext({
      serviceWorkers: 'block',
      acceptDownloads: false,
      ignoreHTTPSErrors: false,
    });
    const page = await context.newPage();
    await attachGuards(state, context, page);
    await countCommittedNavigations(state, context, page);
    context.on('page', (opened) => {
      if (opened !== page) {
        state.pages += 1;
      }
    });
    if (seed !== undefined) {
      await state.deadline.run(() => runSeed(state, page, seed));
    }
    return new Session(state, page, shutdown);
  } catch (error) {
    await shutdown();
    throw asCliError(error);
  }
}
