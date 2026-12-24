// The mailed-link screens (`/sign-in/magic`, `/invite`, the login page's mail form) against the
// PRODUCTION bundle. That bundle has no fixture backend: every `/v1/**` call is a real network
// request, so a spec can answer it with `page.route` and read exactly what the page put on the wire.
// The fixtures build replaces HTTP and could not prove any of the secrecy rules.
//
// Nothing here writes a file unless `EVIDGATE_SHOTS_DIR` is set (see `shot`).
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, type Locator, type Page, type Request, type Route } from '@playwright/test';

export const LOCALES = ['en', 'vi'] as const;
export type Locale = (typeof LOCALES)[number];
export type Theme = 'light' | 'dark';

/** One viewport per layout the design note names: desktop and a phone. */
export const VIEWPORTS = {
  desktop: { width: 1440, height: 900 },
  phone: { width: 390, height: 844 },
} as const;
export type ViewportName = keyof typeof VIEWPORTS;

export const MAGIC = '/sign-in/magic';
export const INVITE = '/invite';

/**
 * A synthetic bearer token. Built from parts so no source line is a credential-shaped literal, and
 * unlike any other string on the page, so a single substring search finds every place it leaks to.
 */
export function syntheticToken(label: string): string {
  return ['tok', label, 'Zk4Tn8Lw2Vb7Xc9Pd3Rf6Hg1Js5Mq0Ae'].join('_');
}

export function localePath(locale: Locale, route: string, tail = ''): string {
  return `/${locale}${route}${tail}`;
}

// ---------------------------------------------------------------------------------------------
// The API double
// ---------------------------------------------------------------------------------------------

export interface Reply {
  readonly status: number;
  readonly body?: unknown;
  readonly headers?: Readonly<Record<string, string>>;
}

export function errorReply(
  status: number,
  code: string,
  headers: Readonly<Record<string, string>> = {},
): Reply {
  return {
    status,
    headers,
    body: { error: { code, message: `${code} (test)`, request_id: 'req-test', retryable: false } },
  };
}

/** A refusal the caller may retry after the wait; `seconds: '0'` is retryable at once. */
export function retryableError(status: number, code: string, seconds: string): Reply {
  return {
    status,
    headers: { 'Retry-After': seconds },
    body: { error: { code, message: `${code} (test)`, request_id: 'req-test', retryable: true } },
  };
}

export const NO_CONTENT: Reply = { status: 204 };
export const ACCEPTED: Reply = { status: 202, body: {} };
export const TOO_MANY = errorReply(429, 'rate_limited', { 'Retry-After': '120' });
export const UNAVAILABLE = errorReply(503, 'unavailable', { 'Retry-After': '90' });
export const TOKEN_INVALID = errorReply(401, 'token_invalid');
export const ANONYMOUS = errorReply(401, 'unauthenticated');

export const MEMBER_ADDRESS = 'ana.member@example.test';

/** What the double answers; every field is changeable while a test runs. */
export class ApiDouble {
  providers: Reply = { status: 200, body: { providers: ['google'], magic_link: true } };
  /** `anonymous` answers 401 on the session read, `signed-in` lists one organization. */
  session: 'anonymous' | 'signed-in' | 'unavailable' = 'anonymous';
  email: string | null = MEMBER_ADDRESS;
  requestLink: Reply | ((body: unknown) => Reply) = ACCEPTED;
  verify: Reply = NO_CONTENT;
  invite: Reply = NO_CONTENT;
  logout: Reply = NO_CONTENT;
  /** While set, the verify and invite answers wait for it, so a test can press twice mid-flight. */
  hold: Promise<void> | null = null;
  /** While set, the mail-link request answer waits, for the form's own sending state. */
  holdRequest: Promise<void> | null = null;
  /** While set, the session read and the sign-out answer wait, for their in-flight states. */
  holdOrgs: Promise<void> | null = null;
  holdLogout: Promise<void> | null = null;
  /** Calls no handler knew; a test that expects none asserts this stays empty. */
  readonly unhandled: string[] = [];

  async install(page: Page): Promise<void> {
    await page.route('**/v1/**', (route) => this.answer(route));
  }

  private async answer(route: Route): Promise<void> {
    const request = route.request();
    const { pathname } = new URL(request.url());
    const call = `${request.method()} ${pathname}`;
    const reply = await this.replyFor(call, request);
    if (reply === null) {
      this.unhandled.push(call);
      return fulfil(route, errorReply(404, 'not_found'));
    }
    return fulfil(route, reply);
  }

  private async replyFor(call: string, request: Request): Promise<Reply | null> {
    switch (call) {
      case 'GET /v1/auth/providers':
        return this.providers;
      case 'GET /v1/orgs':
        await this.holdOrgs;
        return this.orgs();
      case 'GET /v1/me':
        return this.session === 'signed-in'
          ? {
              status: 200,
              body: {
                id: '018f0000-0000-7000-8000-0000000000a1',
                email: this.email ?? 'unused@example.test',
                display_name: null,
                preferred_locale: null,
              },
            }
          : ANONYMOUS;
      case 'GET /v1/me/permissions':
        return this.session === 'signed-in'
          ? { status: 200, body: { items: [], next_cursor: null } }
          : ANONYMOUS;
      case 'GET /v1/orgs/018f0000-0000-7000-8000-000000000001/projects':
        return this.session === 'signed-in'
          ? { status: 200, body: { items: [], next_cursor: null } }
          : ANONYMOUS;
      case 'POST /v1/auth/magic-link/request': {
        const body: unknown = request.postDataJSON();
        await this.holdRequest;
        return typeof this.requestLink === 'function' ? this.requestLink(body) : this.requestLink;
      }
      case 'POST /v1/auth/magic-link/verify':
        await this.hold;
        return this.verify;
      case 'POST /v1/auth/invite-token':
        await this.hold;
        return this.invite;
      case 'POST /v1/auth/logout':
        await this.holdLogout;
        return this.logout;
      default:
        return null;
    }
  }

  private orgs(): Reply {
    switch (this.session) {
      case 'signed-in':
        return {
          status: 200,
          body: {
            items: [
              {
                id: '018f0000-0000-7000-8000-000000000001',
                slug: 'acme',
                name: 'Acme',
                status: 'active',
              },
            ],
          },
        };
      case 'unavailable':
        return UNAVAILABLE;
      case 'anonymous':
        return ANONYMOUS;
    }
  }
}

async function fulfil(route: Route, reply: Reply): Promise<void> {
  await route.fulfill({
    status: reply.status,
    ...(reply.headers === undefined ? {} : { headers: { ...reply.headers } }),
    ...(reply.body === undefined
      ? {}
      : { contentType: 'application/json', body: JSON.stringify(reply.body) }),
  });
}

/** A promise a test releases when it wants the held answer to go through. */
export interface Gate {
  readonly promise: Promise<void>;
  release: () => void;
}

export function gate(): Gate {
  let release: () => void = () => undefined;
  const promise = new Promise<void>((resolve) => {
    release = resolve;
  });
  return { promise, release: () => release() };
}

/** Blocks the answer of a held call until `release` runs. */
export function holdAnswers(api: ApiDouble): Gate {
  const held = gate();
  api.hold = held.promise;
  return held;
}

// ---------------------------------------------------------------------------------------------
// What the page did
// ---------------------------------------------------------------------------------------------

export interface RequestRecord {
  readonly url: string;
  readonly method: string;
  readonly postData: string | null;
  readonly navigation: boolean;
  headers: Record<string, string>;
}

/** Every request, console message and page error of one page, from now on. */
export class Observation {
  readonly requests: RequestRecord[] = [];
  readonly console: string[] = [];
  readonly pageErrors: string[] = [];
  private readonly pending: Promise<void>[] = [];

  constructor(page: Page) {
    page.on('request', (request) => {
      const record: RequestRecord = {
        url: request.url(),
        method: request.method(),
        postData: request.postData(),
        navigation: request.isNavigationRequest(),
        headers: request.headers(),
      };
      this.requests.push(record);
      // `allHeaders` adds the ones the browser sets itself (Referer, Cookie).
      this.pending.push(
        request.allHeaders().then(
          (all) => {
            record.headers = all;
          },
          () => undefined,
        ),
      );
    });
    page.on('console', (message) => this.console.push(`${message.type()}: ${message.text()}`));
    page.on('pageerror', (error) => this.pageErrors.push(error.message));
  }

  async settle(): Promise<void> {
    await Promise.all(this.pending);
  }

  /** The calls to the API, as `METHOD /v1/path`. */
  api(): string[] {
    return this.requests
      .filter((r) => new URL(r.url).pathname.startsWith('/v1/'))
      .map((r) => `${r.method} ${new URL(r.url).pathname}`);
  }

  /** The calls that spend a link: a verify or an invite-token post. */
  spends(): RequestRecord[] {
    return this.requests.filter(
      (r) =>
        r.method === 'POST' &&
        /\/v1\/auth\/(magic-link\/verify|invite-token)$/.test(new URL(r.url).pathname),
    );
  }

  /** Mark the end of what a step is allowed to have sent. */
  mark(): number {
    return this.requests.length;
  }

  since(mark: number): RequestRecord[] {
    return this.requests.slice(mark);
  }
}

export interface PageState {
  readonly url: string;
  readonly referrer: string;
  readonly historyLength: number;
  readonly historyState: string;
  readonly local: string;
  readonly session: string;
  readonly cookie: string;
  readonly indexedDb: string;
  readonly caches: string;
  readonly html: string;
  readonly resources: string;
}

/** Everything a page can keep: history, storage, cookies, IndexedDB, Cache API, the DOM. */
export async function pageState(page: Page): Promise<PageState> {
  return page.evaluate(async () => ({
    url: location.href,
    referrer: document.referrer,
    historyLength: history.length,
    historyState: JSON.stringify(history.state),
    local: JSON.stringify(Object.entries(localStorage)),
    session: JSON.stringify(Object.entries(sessionStorage)),
    cookie: document.cookie,
    indexedDb: JSON.stringify((await indexedDB.databases()).map((db) => db.name)),
    caches: JSON.stringify(await caches.keys()),
    html: document.documentElement.outerHTML,
    // The navigation entry names the address the visitor typed (fragment included); every other
    // entry is a request the page itself made, and none of those may carry the token.
    resources: performance
      .getEntries()
      .filter((entry) => entry.entryType !== 'navigation')
      .map((entry) => entry.name)
      .join('\n'),
  }));
}

/**
 * Where `token` shows up outside the one POST body that is allowed to carry it. Empty means it
 * never left memory except through that body. `allowedPosts` is the number of bodies expected.
 */
export function leaks(
  token: string,
  observation: Observation,
  states: readonly PageState[],
  allowedPosts: number,
): string[] {
  const found: string[] = [];
  let posts = 0;
  for (const request of observation.requests) {
    const where = `${request.method} ${request.url}`;
    if (request.url.includes(token)) found.push(`url of ${where}`);
    for (const [name, value] of Object.entries(request.headers)) {
      if (value.includes(token)) found.push(`header ${name} of ${where}`);
    }
    if (request.postData?.includes(token)) {
      if (request.method === 'POST') posts += 1;
      else found.push(`body of ${where}`);
    }
  }
  if (posts !== allowedPosts) found.push(`${posts} POST bodies carry it, expected ${allowedPosts}`);
  for (const text of [...observation.console, ...observation.pageErrors]) {
    if (text.includes(token)) found.push(`console/page error: ${text.slice(0, 80)}`);
  }
  states.forEach((state, index) => {
    for (const [name, value] of Object.entries(state)) {
      if (String(value).includes(token)) found.push(`${name} of state ${index}`);
    }
  });
  return found;
}

// ---------------------------------------------------------------------------------------------
// Rendering helpers
// ---------------------------------------------------------------------------------------------

/** Chooses the theme before the app reads it, like a returning visitor's stored choice. */
export async function seedTheme(page: Page, theme: Theme): Promise<void> {
  await page.addInitScript((stored) => {
    localStorage.setItem('evidgate-theme', stored);
  }, theme);
}

/**
 * The page's pixels, as a buffer. Written to `EVIDGATE_SHOTS_DIR/<name>.png` only when that
 * variable is set; otherwise nothing touches the disk.
 */
function keep(name: string, buffer: Buffer): Buffer {
  const directory = process.env['EVIDGATE_SHOTS_DIR'];
  if (directory !== undefined && directory !== '') {
    mkdirSync(directory, { recursive: true });
    writeFileSync(join(directory, `${name}.png`), buffer);
  }
  return buffer;
}

export async function shot(page: Page, name: string): Promise<Buffer> {
  return keep(name, await page.screenshot({ animations: 'disabled', caret: 'hide' }));
}

/** One element's pixels, kept under `name` like `shot`. */
export async function elementShot(page: Page, selector: string, name: string): Promise<Buffer> {
  const buffer = await page.locator(selector).screenshot({ animations: 'disabled', caret: 'hide' });
  return keep(name, buffer);
}

/** The page is wider than its window: a horizontal scrollbar would appear. */
export async function overflowsHorizontally(page: Page): Promise<boolean> {
  return page.evaluate(
    () => document.documentElement.scrollWidth > document.documentElement.clientWidth,
  );
}

/** The ready contract of a link page: its one heading is on screen and the session check ended. */
export const HEADING = '#link-page-heading';

export async function openLink(
  page: Page,
  locale: Locale,
  route: string,
  token: string | null,
): Promise<void> {
  const tail =
    token === null ? '' : `#${route === MAGIC ? 't' : 'invite_token'}=${encodeURIComponent(token)}`;
  await page.goto(localePath(locale, route, tail));
  await expect(page.locator(HEADING)).toBeVisible();
}

/** The live region the page announces through: its text, trimmed. */
export function liveRegions(page: Page): Locator {
  return page.locator('app-live-status');
}

/** Every live region's text joined, so a spec can assert on "what a screen reader was told". */
export async function spoken(page: Page): Promise<string> {
  const texts = await page
    .locator('app-live-status, [role="status"], [role="alert"], [aria-live]:not([aria-live="off"])')
    .allTextContents();
  return texts.join(' ').replace(/\s+/g, ' ').trim();
}

/** The window key the URL recorder keeps its list under. */
interface UrlWindow extends Window {
  __urls?: string[];
}

/**
 * Records every router URL change from before the app boots: a `history.pushState`/`replaceState`
 * call appended to `window.__urls`, so a test can prove where a guard or callback navigated.
 */
export async function recordUrls(page: Page): Promise<void> {
  await page.addInitScript(() => {
    const seen: string[] = [];
    (window as UrlWindow).__urls = seen;
    const push = history.pushState.bind(history);
    history.pushState = (...args: Parameters<History['pushState']>): void => {
      push(...args);
      seen.push(location.href);
    };
    const replace = history.replaceState.bind(history);
    history.replaceState = (...args: Parameters<History['replaceState']>): void => {
      replace(...args);
      seen.push(location.href);
    };
  });
}

/** The URLs the router visited since `recordUrls` was installed. */
export async function visitedUrls(page: Page): Promise<string[]> {
  return page.evaluate(() => (window as UrlWindow).__urls ?? []);
}

/** What holds focus, as a short string a failing assertion can print. */
export async function focused(page: Page): Promise<string> {
  return page.evaluate(() => {
    const element = document.activeElement;
    if (element === null || element === document.body) return 'body';
    const label = (element.textContent ?? '').trim().replace(/\s+/g, ' ').slice(0, 40);
    return `${element.tagName.toLowerCase()}#${element.id}|${label}`;
  });
}
