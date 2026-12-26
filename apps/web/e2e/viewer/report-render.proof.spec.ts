import { expect, test, type Page } from '@playwright/test';

import { realPlaywrightReport, startHosts, type Hosts } from './viewer-hosts.support';

// What an engine prints when the policy refuses a load; nothing else may appear on the console.
const REFUSED = /Content[ -]Security[ -]Policy|Refused to|Failed to load resource|blocked/i;
// How each engine words the rejection of a refused fetch, which the report leaves unhandled.
const REFUSED_FETCH =
  /^(TypeError: )?(Failed to fetch|Load failed|NetworkError when attempting to fetch resource\.)$/;

let hosts: Hosts;
let report: Buffer;

test.beforeAll(async () => {
  report = realPlaywrightReport();
  hosts = await startHosts();
});

test.afterAll(async () => {
  await hosts.close();
});

function serve(path: string, body: Buffer): string {
  hosts.documents.set(path, { body, confined: true, frameAncestor: hosts.app });
  return `${hosts.content}${path}?t=token`;
}

interface Watched {
  /** Console errors and page errors that are not the report being refused a load. */
  problems: string[];
  /** The addresses the policy refused, as the page itself reported them. */
  refused: string[];
}

async function watch(page: Page): Promise<Watched> {
  const watched: Watched = { problems: [], refused: [] };
  await page.exposeFunction('reportRefused', (uri: string) => watched.refused.push(uri));
  await page.addInitScript(() => {
    document.addEventListener('securitypolicyviolation', (event) => {
      void (window as unknown as { reportRefused(uri: string): void }).reportRefused(
        event.blockedURI,
      );
    });
  });
  page.on('console', (message) => {
    if (message.type() === 'error' && !REFUSED.test(message.text())) {
      watched.problems.push(message.text());
    }
  });
  page.on('pageerror', (error) => {
    if (!REFUSED_FETCH.test(error.message)) {
      watched.problems.push(error.message);
    }
  });
  return watched;
}

/** The only loads a real report is refused are its separate attachment files (and the browser's icon). */
function expectOnlyAttachmentsRefused({ problems, refused }: Watched): void {
  expect(problems).toEqual([]);
  const own = [`${hosts.content}/data/`, `${hosts.content}/favicon.ico`];
  expect(refused.filter((uri) => !own.some((start) => uri.startsWith(start)))).toEqual([]);
}

async function expectListAndFailure(page: Page): Promise<void> {
  await expect(page.getByRole('link', { name: 'checkout total is shown' })).toBeVisible();
  await page.getByRole('link', { name: 'checkout discount is applied' }).click();
  await expect(page.getByText('total 36').first()).toBeVisible();
  await expect(page.getByText('toHaveText').first()).toBeVisible();
}

test('RealReport_OpenedByItsAddress_DrawsTheListAndTheFailure', async ({ page }) => {
  const watched = await watch(page);

  await page.goto(serve('/real', report));

  await expectListAndFailure(page);
  expect(await page.evaluate(() => document.compatMode)).toBe('CSS1Compat');
  expect(await page.evaluate(() => window.origin)).toBe('null');
  expectOnlyAttachmentsRefused(watched);
});

test('RealReport_OpenedFromTheApp_DrawsInANewTabWithoutAnOpener', async ({ page }) => {
  const url = serve('/real', report);
  hosts.pages.set('/open', `<a href="${url}" target="_blank" rel="noopener">open</a>`);
  await page.goto(`${hosts.app}/open`);

  const opened = page.waitForEvent('popup');
  await page.getByRole('link', { name: 'open' }).click();
  const tab = await opened;
  const problems: string[] = [];
  tab.on('pageerror', (error) => {
    if (!REFUSED_FETCH.test(error.message)) {
      problems.push(error.message);
    }
  });

  await expectListAndFailure(tab);
  expect(await tab.evaluate(() => window.opener === null)).toBe(true);
  expect(problems).toEqual([]);
});

// A report that tells its parent it ran: a refused frame never does.
const ANNOUNCES = Buffer.from("<p>drawn</p><script>parent.postMessage('drawn', '*')</script>");

async function framedMessages(page: Page, parentUrl: string): Promise<string[]> {
  const src = serve('/announces', ANNOUNCES);
  const parent = new URL(parentUrl);
  hosts.pages.set(
    parent.pathname,
    `<script>window.seen = []; addEventListener('message', (e) => seen.push(e.data));</script><iframe src="${src}"></iframe>`,
  );
  await page.goto(parentUrl);
  await page.waitForTimeout(1_500);
  return page.evaluate(() => (window as unknown as { seen: string[] }).seen);
}

test('Report_FramedByTheApp_Runs', async ({ page }) => {
  expect(await framedMessages(page, `${hosts.app}/frame`)).toEqual(['drawn']);
});

test('Report_FramedByAnyOtherOrigin_NeverRuns', async ({ page }) => {
  expect(await framedMessages(page, `${hosts.content}/elsewhere`)).toEqual([]);
});

for (const [name, text, body] of [
  ['Utf8ByteOrderMark', 'marked', Buffer.from('\uFEFF<!doctype html><p>marked</p>')],
  [
    'OwnDoctype',
    'typed',
    Buffer.from('<!DOCTYPE html><html><head></head><body>typed</body></html>'),
  ],
  ['Latin1Bytes', 'caf', Buffer.from('<p>caf\u00e9</p>', 'latin1')],
] as const) {
  test(`Report_With${name}_StillDrawsInStandardsMode`, async ({ page }) => {
    await page.goto(serve(`/${name}`, body));

    await expect(page.locator('body')).toContainText(text);
    expect(await page.evaluate(() => document.compatMode)).toBe('CSS1Compat');
  });
}
