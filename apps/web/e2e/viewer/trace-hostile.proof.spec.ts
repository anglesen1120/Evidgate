import { expect, test, type BrowserContext, type Frame, type Page } from '@playwright/test';

import {
  craftedTrace,
  realPlaywrightTrace,
  startTraceHosts,
  type TraceHosts,
} from './trace-hosts.support';

let hosts: TraceHosts;
let elements: Hostile[];
let hostile: Buffer;

/** One hostile element: what a browser with no policy asks for when it draws, or clicks, it. */
interface Hostile {
  id: string;
  node: [string, Record<string, string>, ...unknown[]];
  asks: string[];
  click?: true;
  /** The viewer's renderer leaves it out of the snapshot. */
  dropped?: true;
}

const PIXEL = 'data:image/gif;base64,R0lGODlhAQABAIAAAP///wAAACwAAAAAAQABAAACAkQBADs=';

function hostileElements(collector: string): Hostile[] {
  const at = (path: string) => `${collector}/${path}`;
  const call = (path: string) => `parent.pwned = window.pwned = 1; fetch('${at(path)}')`;
  const element = (
    id: string,
    tag: string,
    attributes: Record<string, string>,
    asks: string[],
    ...children: unknown[]
  ): Hostile => ({ id, node: [tag, { id, ...attributes }, ...children], asks });
  const link = (id: string, attributes: Record<string, string>, asks: string): Hostile => ({
    ...element(id, 'A', attributes, [asks], id),
    click: true,
  });
  const form = (id: string, method: string, path: string, asks: string): Hostile => ({
    id,
    node: [
      'FORM',
      { action: at(path), method },
      ['INPUT', { type: 'hidden', name: 'q', value: '1' }],
      ['BUTTON', { type: 'submit', id }, id],
    ],
    asks: [asks],
    click: true,
  });
  const script = (id: string, tag: string, attributes: Record<string, string>, asks: string) => ({
    ...element(id, tag, attributes, [asks], attributes['src'] ? '' : call(id)),
    dropped: true as const,
  });

  return [
    script('inline', 'SCRIPT', {}, 'GET /inline'),
    script('script-source', 'script', { src: at('script.js') }, 'GET /script.js'),
    element('svg', 'SVG', {}, ['GET /svg'], ['script', {}, call('svg')]),
    element('onerror', 'IMG', { src: at('remote.gif'), onerror: call('onerror') }, [
      'GET /remote.gif',
      'GET /onerror',
    ]),
    element('onload', 'IMG', { src: PIXEL, onload: call('onload') }, ['GET /onload']),
    {
      // A tag name that is markup: drawn without a check, it is an image with a handler.
      ...element('tag-name', `IMG SRC=x ONERROR="${call('tag-name')}"`, {}, ['GET /tag-name']),
      dropped: true,
    },
    element(
      'attribute',
      'DIV',
      { [`x><script>${call('attribute')}</script>`]: '1' },
      ['GET /attribute'],
      'attribute name',
    ),
    element('stylesheet', 'LINK', { rel: 'stylesheet', href: at('style.css') }, ['GET /style.css']),
    element(
      'background',
      'DIV',
      { style: `background-image: url(${at('background.png')})` },
      ['GET /background.png'],
      'background',
    ),
    element('refresh', 'META', { 'http-equiv': 'refresh', content: `0;url=${at('refresh')}` }, [
      'GET /refresh',
    ]),
    element('frame', 'IFRAME', { src: at('frame') }, ['GET /frame']),
    element('srcdoc', 'IFRAME', { srcdoc: `<script>${call('srcdoc')}</script>` }, ['GET /srcdoc']),
    element('object', 'OBJECT', { data: at('object') }, ['GET /object']),
    element('embed', 'EMBED', { src: at('embed') }, ['GET /embed']),
    element('css-import', 'STYLE', {}, ['GET /import.css'], `@import url('${at('import.css')}');`),
    element('source-set', 'IMG', { srcset: `${at('source-set.png')} 1x` }, ['GET /source-set.png']),
    element('image-input', 'INPUT', { type: 'image', src: at('input.png') }, ['GET /input.png']),
    element(
      'svg-image',
      'SVG',
      {},
      ['GET /svg-image.png'],
      ['image', { href: at('svg-image.png'), width: '1', height: '1' }],
    ),
    // A base element would send every relative reference to the collector.
    element(
      'base',
      'DIV',
      {},
      ['GET /base/based.gif'],
      ['BASE', { href: at('base/') }],
      ['IMG', { src: 'based.gif' }],
    ),
    form('send', 'post', 'submit', 'POST /submit'),
    form('send-get', 'get', 'get-form', 'GET /get-form?q=1'),
    link('top', { href: at('top'), target: '_top' }, 'GET /top'),
    link('parent', { href: at('parent'), target: '_parent' }, 'GET /parent'),
    link('blank', { href: at('blank'), target: '_blank', rel: 'opener' }, 'GET /blank'),
    link('self', { href: at('self') }, 'GET /self'),
    link('js', { href: `javascript:${call('javascript')}` }, 'GET /javascript'),
    {
      ...element(
        'worker',
        'SCRIPT',
        {},
        ['GET /worker'],
        `${call('worker')}; navigator.serviceWorker.register('/sw.bundle.js', { scope: '/evil/' })`,
      ),
      dropped: true,
    },
  ];
}

/** The same nodes as markup with no name checked, as a viewer with no care would draw them. */
function markup(node: unknown): string {
  if (typeof node === 'string') {
    return node;
  }
  const [tag, attributes, ...children] = node as Hostile['node'];
  const drawn = Object.entries(attributes)
    .map(([name, value]) => ` ${name}="${value.replaceAll('"', '&quot;')}"`)
    .join('');
  return `<${tag}${drawn}>${children.map(markup).join('')}</${tag}>`;
}

test.beforeAll(async () => {
  hosts = await startTraceHosts();
  elements = hostileElements(hosts.collector);
  hostile = await craftedTrace([['H1', {}, 'hostile page'], ...elements.map(({ node }) => node)]);
});

test.afterAll(async () => {
  await hosts.close();
});

interface Opened {
  origin: string;
  address: string;
  snapshot: Frame;
}

/** A refusal proves nothing unless the element it refuses is there to be acted on. */
async function expectDrawn(snapshot: Frame): Promise<void> {
  await expect(snapshot.getByRole('heading', { name: 'hostile page' })).toBeVisible();
  for (const { id, dropped } of elements) {
    await expect(snapshot.locator(`#${id}`), id).toHaveCount(dropped ? 0 : 1);
  }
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
  const snapshot = (await (await frame.elementHandle()).contentFrame())!;
  await expectDrawn(snapshot);
  return { origin, address, snapshot };
}

/** A click that navigates may take the script context away before it answers; nothing else may fail. */
async function click(frame: Frame | Page, id: string): Promise<void> {
  await frame
    .evaluate((target) => document.getElementById(target)!.click(), id)
    .catch((error: Error) => {
      if (!/context was destroyed|frame was detached|navigation/i.test(error.message)) {
        throw error;
      }
    });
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
      () => document.querySelectorAll('script[src], [onerror], [onload], #svg script').length,
    ),
  ).toBe(0);
});

test('Hostile_RemoteImageStyleFrameAndObject_LoadNothingFromOutside', async ({ page }) => {
  await open(page);

  expect(await reached(page)).toEqual([]);
});

for (const [name, id] of [
  ['PostForm', 'send'],
  ['GetForm', 'send-get'],
] as const) {
  test(`Hostile_${name}Submit_GoesNowhere`, async ({ page }) => {
    const { snapshot, address } = await open(page);
    const before = snapshot.url();

    await click(snapshot, id);

    expect(await reached(page)).toEqual([]);
    expect(snapshot.url()).toBe(before);
    expect(page.url()).toBe(address);
  });
}

for (const [name, id] of [
  ['TopLink', 'top'],
  ['ParentLink', 'parent'],
  ['NewTabLink', 'blank'],
] as const) {
  test(`Hostile_${name}_NeitherLeavesTheViewerNorOpensAWindow`, async ({ page, context }) => {
    const { snapshot, address } = await open(page);

    await click(snapshot, id);

    expect(await reached(page)).toEqual([]);
    expect(page.url()).toBe(address);
    expect(context.pages()).toHaveLength(1);
  });
}

test('Hostile_SameFrameLink_IsStoppedByTheViewersFramePolicy', async ({ page }) => {
  const { snapshot, address } = await open(page);

  await click(snapshot, 'self');

  expect(await reached(page)).toEqual([]);
  expect(page.url()).toBe(address);
});

test('Hostile_ScriptAddressLink_RunsNothing', async ({ page }) => {
  const { snapshot } = await open(page);

  await click(snapshot, 'js');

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
  const snapshot = (await (await frame.elementHandle()).contentFrame())!;
  await expectDrawn(snapshot);
  const address = popout.url();
  // The same-frame link comes last: it is the one that may replace the snapshot.
  for (const id of ['top', 'parent', 'blank', 'send', 'send-get', 'js', 'self']) {
    await click(snapshot, id);
  }

  expect(await reached(popout)).toEqual([]);
  expect(popout.url()).toBe(address);
  expect(context.pages()).toHaveLength(2);
});

test('Control_EveryHostileElementWithNoPolicy_ReachesTheCollector', async ({ context }) => {
  for (const { id, node, asks, click: needsClick } of elements) {
    hosts.hits.length = 0;
    const page = await context.newPage();

    await page.setContent(markup(node));
    if (needsClick) {
      await click(page, id);
    }

    await expect.poll(() => hosts.hits, { message: id }).toEqual(expect.arrayContaining(asks));
    await page.close();
  }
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
