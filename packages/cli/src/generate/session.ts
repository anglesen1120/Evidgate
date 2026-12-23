// One bounded, origin-guarded exploration session: a headless Chromium whose every
// connection goes through the local guard proxy, plus context-level routing that refuses
// unapproved schemes and origins (including WebSockets) before the network stack sees them.
import type { Browser, BrowserContext, Page, Request, Route } from '@playwright/test';

import { CliError } from '../errors.js';
import { startGuardProxy, type GuardProxy } from './guardProxy.js';
import { createOriginPolicy, type OriginPolicy, type Resolver } from './originPolicy.js';
import type { Playwright } from './playwrightHost.js';
import { loadSeed, type SeedFunction } from './seed.js';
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

function capError(cap: keyof ExplorationCaps): CliError {
  return new CliError(`exploration exceeded its ${cap} cap`, { code: 'exploration_failed' });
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
  fatal: CliError | undefined;
  refused: boolean;
  pages: number;
}

function elapsedMs(state: SessionState): number {
  return Date.now() - state.startedAt;
}

function remainingMs(state: SessionState): number {
  return Math.max(1, state.caps.seconds * 1000 - elapsedMs(state));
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

class Session implements ExplorationSession {
  readonly page: Page;
  readonly #state: SessionState;
  readonly #browser: Browser;
  readonly #context: BrowserContext;
  readonly #proxy: GuardProxy;
  #closing: Promise<void> | undefined;

  constructor(
    state: SessionState,
    browser: Browser,
    context: BrowserContext,
    page: Page,
    proxy: GuardProxy,
  ) {
    this.#state = state;
    this.#browser = browser;
    this.#context = context;
    this.page = page;
    this.#proxy = proxy;
  }

  async goto(path: string): Promise<void> {
    const state = this.#state;
    throwIfFatal(state);
    const target = resolveTarget(state.baseUrl, path);
    if (!state.policy.allowsUrl(target)) {
      throw originError();
    }
    state.pages += 1;
    throwIfOverPages(state);
    throwIfOverSeconds(state);
    try {
      await this.page.goto(target, { timeout: remainingMs(state), waitUntil: 'load' });
    } catch (error) {
      throwIfFatal(state);
      assertOnAllowedPage(state, this.page);
      throwIfOverSeconds(state);
      // The navigation timeout is always the remaining wall-clock budget.
      if (error instanceof Error && error.name === 'TimeoutError') {
        throw capError('seconds');
      }
      throw new CliError('the page navigation failed', { code: 'exploration_failed' });
    }
    throwIfFatal(state);
    assertOnAllowedPage(state, this.page);
    throwIfOverSeconds(state);
    await checkDomBytes(state, this.page);
    throwIfOverSeconds(state);
  }

  async checkpoint(): Promise<void> {
    const state = this.#state;
    throwIfFatal(state);
    throwIfOverPages(state);
    throwIfOverSeconds(state);
    try {
      await this.page.waitForLoadState('networkidle', { timeout: remainingMs(state) });
    } catch (error) {
      throwIfFatal(state);
      assertOnAllowedPage(state, this.page);
      throwIfOverSeconds(state);
      if (error instanceof Error && error.name === 'TimeoutError') {
        throw capError('seconds');
      }
    }
    throwIfFatal(state);
    assertOnAllowedPage(state, this.page);
    throwIfOverSeconds(state);
    await checkDomBytes(state, this.page);
    throwIfOverSeconds(state);
  }

  takeRefusal(): boolean {
    const seen = this.#state.refused;
    this.#state.refused = false;
    return seen;
  }

  close(): Promise<void> {
    this.#closing ??= (async () => {
      try {
        await this.#context.close();
      } catch {
        // Closing a failed context is best effort; the browser and proxy close below.
      }
      try {
        await this.#browser.close();
      } catch {
        // Same: the guard proxy is torn down regardless.
      }
      await this.#proxy.close();
    })();
    return this.#closing;
  }
}

async function closeQuietly(
  context: BrowserContext | undefined,
  browser: Browser | undefined,
  proxy: GuardProxy | undefined,
): Promise<void> {
  try {
    await context?.close();
  } catch {
    // Best-effort cleanup after a failed open.
  }
  try {
    await browser?.close();
  } catch {
    // Best-effort cleanup after a failed open.
  }
  try {
    await proxy?.close();
  } catch {
    // Best-effort cleanup after a failed open.
  }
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
  const state: SessionState = {
    policy,
    caps: options.caps,
    baseUrl: options.baseUrl,
    startedAt: Date.now(),
    fatal: undefined,
    refused: false,
    pages: 0,
  };
  let proxy: GuardProxy | undefined;
  let browser: Browser | undefined;
  let context: BrowserContext | undefined;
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
    context.on('page', (opened) => {
      if (opened !== page) {
        state.pages += 1;
      }
    });
    if (seed !== undefined) {
      await runSeed(state, page, seed);
    }
    return new Session(state, browser, context, page, proxy);
  } catch (error) {
    await closeQuietly(context, browser, proxy);
    throw error;
  }
}
