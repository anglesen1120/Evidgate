// Where the mailed-link token can go: the two link pages are the only surfaces that ever hold it,
// and it may leave memory through exactly one channel — the POST body of the button press — never
// a URL, query, Referer, history entry, storage, cookie, console line or the DOM.
//
// Runs against the PRODUCTION bundle (`playwright.config.ts`, `dist/browser`): every `/v1/**` call
// is a real network request answered here by `page.route`, so the request log below is what the
// browser would have sent. The fixtures build replaces HTTP and could not prove any of this.
import { expect, test, type Page } from '@playwright/test';

import {
  ApiDouble,
  errorReply,
  HEADING,
  holdAnswers,
  INVITE,
  leaks,
  localePath,
  MAGIC,
  Observation,
  pageState,
  recordUrls,
  shot,
  syntheticToken,
  TOKEN_INVALID,
  visitedUrls,
} from './support';

interface LinkCase {
  readonly name: string;
  readonly route: string;
  /** The fragment key the mailed link carries the token under. */
  readonly key: string;
  /** The mail form / invite endpoint the press calls. */
  readonly spend: string;
  readonly bodyKey: string;
}

const LINKS: readonly LinkCase[] = [
  {
    name: 'magic',
    route: MAGIC,
    key: 't',
    spend: 'POST /v1/auth/magic-link/verify',
    bodyKey: 'token',
  },
  {
    name: 'invite',
    route: INVITE,
    key: 'invite_token',
    spend: 'POST /v1/auth/invite-token',
    bodyKey: 'invite_token',
  },
];

const ORG_SETTINGS = '/orgs/018f0000-0000-7000-8000-000000000001/settings';

function pathOf(page: Page): string {
  return new URL(page.url()).pathname;
}

/** A fresh double, observation and URL recorder installed before the first navigation. */
async function setup(page: Page): Promise<{ api: ApiDouble; obs: Observation }> {
  const api = new ApiDouble();
  const obs = new Observation(page);
  await api.install(page);
  await recordUrls(page);
  return { api, obs };
}

async function ready(page: Page): Promise<void> {
  await expect(page.locator('.submit')).toBeVisible();
  await expect(page.locator(HEADING)).toBeVisible();
}

for (const link of LINKS) {
  test.describe(`${link.name} link`, () => {
    test('loading the link sends nothing and strips the fragment', async ({ page }) => {
      const token = syntheticToken(`load-${link.name}`);
      const { api, obs } = await setup(page);
      await page.goto(localePath('en', '/login'));
      await expect(page.locator('#login-heading')).toBeVisible();
      const before = await page.evaluate(() => history.length);

      await page.goto(localePath('en', link.route, `#${link.key}=${token}`));
      await ready(page);
      await obs.settle();
      const state = await pageState(page);
      const url = new URL(state.url);

      expect(url.pathname, 'stays on the link path').toBe(localePath('en', link.route));
      expect(url.hash, 'address bar has no fragment').toBe('');
      expect(url.search).toBe('');
      expect(state.historyLength, 'the entry was replaced, not added').toBe(before + 1);
      expect(obs.spends(), 'no press, so no spend').toEqual([]);
      expect(
        obs.requests.filter((r) => r.method === 'POST'),
        'a GET load never posts',
      ).toEqual([]);
      expect(leaks(token, obs, [state], 0)).toEqual([]);
      expect(api.unhandled).toEqual([]);
      await shot(page, `${link.name}-ready-secrecy`);
    });

    test('one press posts the token once, in its body only, and lands clean', async ({ page }) => {
      const token = syntheticToken(`press-${link.name}`);
      const { api, obs } = await setup(page);
      await page.goto(localePath('en', link.route, `#${link.key}=${token}`));
      await ready(page);
      await obs.settle();
      expect(obs.spends()).toEqual([]);
      const beforePress = await pageState(page);

      if (link.name === 'magic') api.session = 'signed-in';
      await page.locator('.submit').click();
      if (link.name === 'magic') {
        await expect.poll(() => pathOf(page)).toBe('/en/forbidden');
      } else {
        await expect.poll(() => pathOf(page)).toBe(localePath('en', '/login'));
        await expect.poll(() => new URL(page.url()).search).toBe('?reason=invite');
        await expect(page.locator('#login-heading')).toBeVisible();
        await expect(
          page.locator('app-mail-link-form'),
          'no mail form on the invite notice',
        ).toHaveCount(0);
      }
      await obs.settle();
      const after = await pageState(page);
      const spends = obs.spends();

      expect(spends.map((r) => `${r.method} ${new URL(r.url).pathname}`)).toEqual([link.spend]);
      expect(JSON.parse(spends[0]!.postData ?? '')).toEqual({ [link.bodyKey]: token });
      expect(new URL(after.url).hash).toBe('');
      expect(after.url).not.toContain(token);
      expect(leaks(token, obs, [beforePress, after], 1)).toEqual([]);
      if (link.name === 'invite') {
        expect(
          obs.api().filter((call) => call.includes('magic-link')),
          'the invite flow never asks for a sign-in link',
        ).toEqual([]);
        expect(after.historyLength, 'the landing replaced the link entry').toBe(
          beforePress.historyLength,
        );
      }
    });

    test('a double press sends one request', async ({ page }) => {
      const token = syntheticToken(`double-${link.name}`);
      const { api, obs } = await setup(page);
      const gate = holdAnswers(api);
      await page.goto(localePath('en', link.route, `#${link.key}=${token}`));
      await ready(page);
      if (link.name === 'magic') api.session = 'signed-in';

      // Two presses in one task, before Angular can even re-render the disabled button.
      await page.locator('.submit').evaluate((element: HTMLElement) => {
        element.click();
        element.click();
      });
      await expect(page.locator('.submit')).toBeDisabled();
      await expect(page.locator('.submit')).toHaveAttribute('aria-busy', 'true');
      await obs.settle();
      expect(obs.spends(), 'still one in-flight request').toHaveLength(1);

      gate.release();
      if (link.name === 'magic') {
        await expect.poll(() => pathOf(page)).toBe('/en/forbidden');
      } else {
        await expect.poll(() => pathOf(page)).toBe(localePath('en', '/login'));
      }
      await obs.settle();
      expect(obs.spends(), 'the second press never sent').toHaveLength(1);
    });

    test('reload and Back never restore the token or send it again', async ({ page }) => {
      const token = syntheticToken(`reload-${link.name}`);
      const { obs } = await setup(page);
      await page.goto(localePath('en', '/login'));
      await expect(page.locator('#login-heading')).toBeVisible();
      await page.goto(localePath('en', link.route, `#${link.key}=${token}`));
      await ready(page);
      await obs.settle();
      const firstHeading = (await page.locator(HEADING).innerText()).trim();

      await page.reload();
      await expect(page.locator(HEADING)).toBeVisible();
      await expect(page.locator('.submit')).toHaveCount(0);
      await expect
        .poll(async () => (await page.locator(HEADING).innerText()).trim())
        .not.toBe(firstHeading);
      await obs.settle();
      const reloaded = await pageState(page);
      expect(new URL(reloaded.url).hash).toBe('');
      expect(obs.spends()).toEqual([]);
      expect(leaks(token, obs, [reloaded], 0)).toEqual([]);

      await page.goBack();
      await expect(page.locator('#login-heading')).toBeVisible();
      await obs.settle();
      expect(new URL(page.url()).hash).toBe('');
      expect(leaks(token, obs, [await pageState(page)], 0)).toEqual([]);

      await page.goForward();
      await expect(page.locator(HEADING)).toBeVisible();
      await expect(page.locator('.submit')).toHaveCount(0);
      await obs.settle();
      expect(pathOf(page)).toBe(localePath('en', link.route));
      expect(obs.spends()).toEqual([]);
      expect(leaks(token, obs, [await pageState(page)], 0)).toEqual([]);
    });

    test('switching language keeps the token in the fragment, clean address, same history', async ({
      page,
    }) => {
      const token = syntheticToken(`locale-${link.name}`);
      const { obs } = await setup(page);
      await page.goto(localePath('en', '/login'));
      await expect(page.locator('#login-heading')).toBeVisible();
      await page.goto(localePath('en', link.route, `#${link.key}=${token}`));
      await ready(page);
      await obs.settle();
      const before = await pageState(page);

      await page.locator('.locale-toggle').click();
      await expect.poll(() => pathOf(page)).toBe(localePath('vi', link.route));
      await ready(page);
      await obs.settle();
      const after = await pageState(page);
      const target = new URL(after.url);

      expect(target.origin, 'same origin sibling bundle').toBe(new URL(before.url).origin);
      expect(target.hash, 'address bar is clean').toBe('');
      expect(target.search).toBe('');
      expect(after.historyLength, 'location.replace, never assign').toBe(before.historyLength);
      expect(obs.spends(), 'nothing is sent on load').toEqual([]);
      expect(leaks(token, obs, [before, after], 0)).toEqual([]);
      expect(
        obs.requests.some((r) => (r.headers['referer'] ?? '').includes(token)),
        'no Referer carries the token',
      ).toBe(false);
      await shot(page, `${link.name}-ready-vi-secrecy`);

      await page.goBack();
      await expect(page.locator('#login-heading')).toBeVisible();
      await obs.settle();
      expect(page.url()).not.toContain(token);
      expect(leaks(token, obs, [await pageState(page)], 0)).toEqual([]);

      await page.goForward();
      await expect(page.locator(HEADING)).toBeVisible();
      await expect(page.locator('.submit')).toHaveCount(0);
      await obs.settle();
      expect(pathOf(page)).toBe(localePath('vi', link.route));
      expect(new URL(page.url()).hash).toBe('');
      expect(obs.spends()).toEqual([]);
      expect(leaks(token, obs, [await pageState(page)], 0)).toEqual([]);
    });

    test('after a refused link the language switch carries no fragment', async ({ page }) => {
      const token = syntheticToken(`refused-${link.name}`);
      const { api, obs } = await setup(page);
      api.verify = TOKEN_INVALID;
      api.invite = errorReply(422, 'invalid_token');
      await page.goto(localePath('en', link.route, `#${link.key}=${token}`));
      await ready(page);
      await page.locator('.submit').click();
      await expect(page.locator('.submit')).toHaveCount(0);
      await expect(page.locator(HEADING)).toBeVisible();
      await obs.settle();
      const refused = await pageState(page);
      expect(obs.spends()).toHaveLength(1);

      await page.locator('.locale-toggle').click();
      await expect.poll(() => pathOf(page)).toBe(localePath('vi', link.route));
      await expect(page.locator(HEADING)).toBeVisible();
      await expect(page.locator('.submit')).toHaveCount(0);
      await obs.settle();
      const after = await pageState(page);

      expect(new URL(after.url).hash, 'no fragment once the token is unusable').toBe('');
      expect(after.historyLength).toBe(refused.historyLength);
      expect(obs.spends(), 'the other locale does not retry a dropped token').toHaveLength(1);
      expect(leaks(token, obs, [refused, after], 1)).toEqual([]);
    });
  });
}

test('magic: verify success goes to / even when the login page carried a returnUrl', async ({
  page,
}) => {
  const token = syntheticToken('return-url');
  const { api, obs } = await setup(page);
  await page.goto(`${localePath('en', '/login')}?returnUrl=${encodeURIComponent(ORG_SETTINGS)}`);
  await expect(page.locator('#login-heading')).toBeVisible();

  await page.goto(
    `${localePath('en', MAGIC)}?returnUrl=${encodeURIComponent(ORG_SETTINGS)}#t=${token}`,
  );
  await ready(page);
  api.session = 'signed-in';
  await page.locator('.submit').click();
  await expect.poll(() => pathOf(page)).toBe('/en/forbidden');
  await obs.settle();

  const visited = await visitedUrls(page);
  const callback = visited.find((url) => new URL(url).pathname === '/en/auth/callback');
  expect(callback, 'the hand-off reached the callback page').toBeDefined();
  expect(new URL(callback!).searchParams.get('returnUrl'), 'the link flow fixes the target').toBe(
    '/',
  );
  expect(
    visited.some((url) => url.includes('/settings')),
    'nothing from the login returnUrl was visited',
  ).toBe(false);
  expect(
    obs.api().some((call) => /settings|memberships$/.test(call)),
    'no request for the login returnUrl',
  ).toBe(false);
  expect(leaks(token, obs, [await pageState(page)], 1)).toEqual([]);
});
