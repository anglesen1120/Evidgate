import { expect, test, type BrowserContext, type Frame, type Page } from '@playwright/test';

import {
  craftedTrace,
  realPlaywrightTrace,
  startTraceHosts,
  type TraceHosts,
} from './trace-hosts.support';

let hosts: TraceHosts;
let hostile: Buffer;

test.beforeAll(async () => {
  hosts = await startTraceHosts();
  const at = (path: string) => `${hosts.collector}/${path}`;
  const call = (path: string) => `parent.pwned = window.pwned = 1; fetch('${at(path)}')`;
  hostile = await craftedTrace([
    ['H1', {}, 'hostile page'],
    ['SCRIPT', {}, call('inline')],
    ['script', { src: at('script.js') }],
    ['SVG', {}, ['script', {}, call('svg')]],
    ['IMG', { src: at('remote.gif'), onerror: call('onerror'), onload: call('onload') }],
    ['IMG SRC=x ONERROR=alert(1)', {}],
    ['DIV', { [`x><script>${call('attribute')}</script>`]: '1' }, 'attribute name'],
    ['LINK', { rel: 'stylesheet', href: at('style.css') }],
    ['DIV', { style: `background-image: url(${at('background.png')})` }, 'background'],
    ['META', { 'http-equiv': 'refresh', content: `0;url=${at('refresh')}` }],
    ['IFRAME', { src: at('frame'), srcdoc: `<script>${call('srcdoc')}</script>` }],
    ['OBJECT', { data: at('object') }],
    [
      'FORM',
      { action: at('submit'), method: 'post' },
      ['BUTTON', { type: 'submit', id: 'send' }, 'send'],
    ],
    ['A', { href: at('top'), target: '_top', id: 'top' }, 'top link'],
    ['A', { href: at('blank'), target: '_blank', id: 'blank' }, 'new tab link'],
    ['A', { href: at('self'), id: 'self' }, 'same frame link'],
    ['A', { href: `javascript:${call('javascript')}`, id: 'js' }, 'script link'],
    ['SCRIPT', {}, "navigator.serviceWorker.register('/sw.bundle.js', { scope: '/evil/' })"],
  ]);
});

test.afterAll(async () => {
  await hosts.close();
});

interface Opened {
  origin: string;
  address: string;
  snapshot: Frame;
}

/** Opens the hostile trace and returns the frame its snapshot is drawn in. */
async function open(page: Page): Promise<Opened> {
  const origin = hosts.viewerOrigin();
  const address = hosts.open(origin, hostile);
  hosts.hits.length = 0;
  await page.goto(address);
  await page
    .getByText(/setContent|Set content/i)
    .first()
    .click();
  const frame = page.locator('iframe.snapshot-visible');
  await expect(frame.contentFrame().getByRole('heading', { name: 'hostile page' })).toBeVisible();
  const snapshot = (await (await frame.elementHandle())!.contentFrame())!;
  return { origin, address, snapshot };
}

/** What a request the snapshot made would have left behind, after the engine had the time to make it. */
async function reached(page: Page): Promise<string[]> {
  await page.waitForLoadState('networkidle');
  await page.waitForTimeout(500);
  return hosts.hits;
}

const pwned = (page: Page, frame: Frame) =>
  Promise.all([
    page.evaluate(() => (window as { pwned?: number }).pwned),
    frame.evaluate(() => (window as { pwned?: number }).pwned),
  ]);

test('Hostile_ScriptsAndHandlers_NeverRun', async ({ page }) => {
  const { snapshot } = await open(page);

  expect(await reached(page)).toEqual([]);
  expect(await pwned(page, snapshot)).toEqual([undefined, undefined]);
  expect(
    await snapshot.evaluate(
      () => document.querySelectorAll('script[src], [onerror], [onload]').length,
    ),
  ).toBe(0);
});

test('Hostile_RemoteImageStyleFrameAndObject_LoadNothingFromOutside', async ({ page }) => {
  await open(page);

  expect(await reached(page)).toEqual([]);
});

test('Hostile_FormSubmit_GoesNowhere', async ({ page }) => {
  const { snapshot, address } = await open(page);
  const before = snapshot.url();

  await snapshot.evaluate(() => (document.getElementById('send') as HTMLButtonElement).click());

  expect(await reached(page)).toEqual([]);
  expect(snapshot.url()).toBe(before);
  expect(page.url()).toBe(address);
});

for (const [name, id] of [
  ['TopLink', 'top'],
  ['NewTabLink', 'blank'],
] as const) {
  test(`Hostile_${name}_NeitherLeavesTheViewerNorOpensAWindow`, async ({ page, context }) => {
    const { snapshot, address } = await open(page);

    await snapshot.evaluate((target) => document.getElementById(target)!.click(), id);

    expect(await reached(page)).toEqual([]);
    expect(page.url()).toBe(address);
    expect(context.pages()).toHaveLength(1);
  });
}

test('Hostile_SameFrameLink_IsStoppedByTheViewersFramePolicy', async ({ page }) => {
  const { snapshot, address } = await open(page);

  await snapshot.evaluate(() => document.getElementById('self')!.click()).catch(() => undefined);

  expect(await reached(page)).toEqual([]);
  expect(page.url()).toBe(address);
});

test('Hostile_ScriptAddressLink_RunsNothing', async ({ page }) => {
  const { snapshot } = await open(page);

  await snapshot.evaluate(() => document.getElementById('js')!.click());

  expect(await reached(page)).toEqual([]);
  expect(await pwned(page, snapshot)).toEqual([undefined, undefined]);
});

test('Hostile_ServiceWorkerRegistration_LeavesOnlyTheViewersOwn', async ({ page }) => {
  const { origin } = await open(page);
  await reached(page);

  const scopes = await page.evaluate(async () =>
    (await navigator.serviceWorker.getRegistrations()).map((registration) => registration.scope),
  );

  expect(scopes).toEqual([`${origin}/`]);
});

test('Hostile_SnapshotInItsOwnTab_StaysSealed', async ({ page, context }) => {
  await open(page);

  const [popout] = await Promise.all([
    page.waitForEvent('popup'),
    page
      .getByTitle(/new tab/i)
      .first()
      .click(),
  ]);
  const frame = popout.locator('iframe');
  await expect(frame.contentFrame().getByRole('heading', { name: 'hostile page' })).toBeVisible();
  const snapshot = (await (await frame.elementHandle())!.contentFrame())!;
  const address = popout.url();
  for (const id of ['top', 'blank', 'send', 'js', 'self']) {
    await snapshot
      .evaluate((target) => document.getElementById(target)?.click(), id)
      .catch(() => undefined);
  }

  expect(await reached(popout)).toEqual([]);
  expect(popout.url()).toBe(address);
  expect(context.pages()).toHaveLength(2);
});

test('Control_TheSameElementsOutsideTheViewer_ReachTheCollector', async ({ page }) => {
  hosts.hits.length = 0;

  await page.setContent(`<img src="${hosts.collector}/control.gif">`);

  await expect.poll(() => hosts.hits).toEqual(['GET /control.gif']);
});

/** Leaves a mark in every store an origin has, and names what it then holds. */
async function mark(page: Page): Promise<void> {
  await page.evaluate(async () => {
    localStorage.setItem('mark', 'first trace');
    sessionStorage.setItem('mark', 'first trace');
    await (await caches.open('mark')).put('/mark', new Response('first trace'));
    await new Promise<void>((done) => {
      const request = indexedDB.open('mark');
      request.onsuccess = () => done();
    });
  });
}

async function marks(page: Page): Promise<unknown> {
  return page.evaluate(async () => ({
    local: localStorage.getItem('mark'),
    session: sessionStorage.getItem('mark'),
    caches: (await caches.keys()).filter((name) => name === 'mark'),
    databases: (await indexedDB.databases())
      .map((database) => database.name)
      .filter((name) => name === 'mark'),
    workers: (await navigator.serviceWorker.getRegistrations()).map(
      (registration) => registration.scope,
    ),
    controller: new URL(navigator.serviceWorker.controller!.scriptURL).origin,
  }));
}

async function view(context: BrowserContext, origin: string, trace: Buffer): Promise<Page> {
  const page = await context.newPage();
  await page.goto(hosts.open(origin, trace));
  await page
    .getByText(/toHaveText/)
    .first()
    .click();
  await expect(
    page.frameLocator('iframe.snapshot-visible').getByRole('heading', { name: 'total 40' }),
  ).toBeVisible();
  return page;
}

test('SecondTrace_InTheSameBrowser_CannotReadTheFirst', async ({ context }) => {
  const trace = realPlaywrightTrace(hosts.collector);
  const [first, second] = [hosts.viewerOrigin(), hosts.viewerOrigin()];
  const one = await view(context, first, trace);
  await mark(one);

  const other = await view(context, second, trace);

  expect(await marks(other)).toEqual({
    local: null,
    session: null,
    caches: [],
    databases: [],
    workers: [`${second}/`],
    controller: second,
  });
  // The second viewer cannot even ask the first name for anything.
  await expect(
    other.evaluate((origin) => fetch(`${origin}/index.html`, { mode: 'no-cors' }), first),
  ).rejects.toThrow();
  // The control: the first name still holds what was put there.
  expect(await marks(one)).toEqual({
    local: 'first trace',
    session: 'first trace',
    caches: ['mark'],
    databases: ['mark'],
    workers: [`${first}/`],
    controller: first,
  });
});
