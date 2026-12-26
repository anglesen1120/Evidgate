import { createServer, type IncomingHttpHeaders, type Server } from 'node:http';
import {
  createServer as createTcpServer,
  type AddressInfo,
  type Server as TcpServer,
} from 'node:net';
import { expect, test, type Browser, type Frame, type Page } from '@playwright/test';

import {
  CONTENT_TOKEN,
  craftedTrace,
  startTraceHosts,
  type CraftedFile,
  type TraceHosts,
} from './trace-hosts.support';

/**
 * What leaves the viewer while a hostile trace is drawn and used. A proxy sees a request only once it has really left
 * the page and its service worker, so it is the witness: no media file of a snapshot reaches it, and nothing that
 * does reach it names the content token in its address, its headers or its body. A connection opened ahead of any
 * request never shows there, so a bare socket server counts those.
 */

const AWAY = 'http://away.media.example';

interface Sent {
  /** `METHOD address`, or `CONNECT host:port`. */
  line: string;
  headers: IncomingHttpHeaders;
  body: string;
}

let hosts: TraceHosts;
let wire: Server;
const wired: Sent[] = [];
let hint: TcpServer;
let hinted = 0;

test.beforeAll(async () => {
  hosts = await startTraceHosts();
  wire = createServer((request, response) => {
    const sent = { line: `${request.method} ${request.url}`, headers: request.headers, body: '' };
    wired.push(sent);
    request.on('data', (chunk) => (sent.body += chunk));
    response.writeHead(200, { 'content-type': 'text/html' });
    response.end('<h1>wire</h1>');
  });
  wire.on('connect', (request, socket) => {
    wired.push({ line: `CONNECT ${request.url}`, headers: request.headers, body: '' });
    socket.end('HTTP/1.1 502 Bad Gateway\r\n\r\n');
  });
  await new Promise<void>((ready) => wire.listen(0, '127.0.0.1', ready));
  hint = createTcpServer((socket) => {
    hinted += 1;
    socket.destroy();
  });
  await new Promise<void>((ready) => hint.listen(0, '127.0.0.1', ready));
});

test.afterAll(async () => {
  wire.closeAllConnections();
  wire.close();
  hint.close();
  await hosts.close();
});

/** The browsers call their own vendors through the proxy too; only the names these proofs use count. */
const left = () => wired.filter(({ line }) => /media\.example|pw-/.test(line));

/** Firefox with every trimming of a cross-site referrer off, as a reader may have set it. */
const RELAXED = {
  'network.http.referer.disallowCrossSiteRelaxingDefault': false,
  'network.http.referer.disallowCrossSiteRelaxingDefault.pbmode': false,
  'network.http.referer.disallowCrossSiteRelaxingDefault.top_navigation': false,
  'network.http.referer.disallowCrossSiteRelaxingDefault.pbmode.top_navigation': false,
  'privacy.trackingprotection.enabled': false,
};

/** The project's browser as shipped and, for Firefox, once more with its referrer protection relaxed. */
async function eachSetting(
  browser: Browser,
  browserName: string,
  relaxed: () => Promise<Browser>,
  proof: (page: Page, setting: string) => Promise<void>,
): Promise<void> {
  const settings: [string, Browser][] = [['as shipped', browser]];
  if (browserName === 'firefox') {
    settings.push(['relaxed', await relaxed()]);
  }
  for (const [setting, launched] of settings) {
    const page = await newPage(launched);
    await proof(page, setting);
    await page.context().close();
    if (launched !== browser) {
      await launched.close();
    }
  }
}

async function newPage(browser: Browser): Promise<Page> {
  const context = await browser.newContext({
    proxy: {
      server: `http://127.0.0.1:${(wire.address() as AddressInfo).port}`,
      bypass: '.localhost,localhost,127.0.0.1',
    },
  });
  wired.length = 0;
  hinted = 0;
  hosts.hits.length = 0;
  return context.newPage();
}

/** Time for a request that must not happen to happen. */
const settle = (page: Page) => page.waitForTimeout(1_500);

const UNSAFE_URL = ['META', { name: 'referrer', content: 'unsafe-url' }];

/** Opens the viewer on the trace and returns the frame that shows its one snapshot. */
async function draw(page: Page, address: string): Promise<Frame> {
  await page.goto(address);
  await page
    .getByText(/setContent|Set content/i)
    .first()
    .click();
  const snapshot = page.frameLocator('iframe.snapshot-visible');
  await expect(snapshot.getByRole('heading', { name: 'hostile page' })).toBeVisible();
  const frame = await page.locator('iframe.snapshot-visible').elementHandle();
  return (await frame.contentFrame())!;
}

/** Every way to name a media file, with the addresses the viewer's renderer writes for them. */
const MEDIA: readonly [id: string, tag: string, recorded: string, drawn?: string][] = [
  ['absolute', 'VIDEO', `${AWAY}/video.mp4`],
  ['scheme-relative', 'AUDIO', '//away.media.example/audio.mp3'],
  ['relative', 'VIDEO', 'source.webm'],
  [
    'blob-of-a-page',
    'VIDEO',
    'blob:https://media.example/blob.mp4',
    'https://pw-blob--https//media.example/blob.mp4',
  ],
  [
    'blob-naming-a-host',
    'VIDEO',
    'blob:files.media.example/host.mp4',
    'https://pw-blob--files.media.example/host.mp4',
  ],
];

for (const [name, head] of [
  ['AsRecorded', []],
  ['WithAnUnsafeUrlReferrerPolicy', [UNSAFE_URL]],
] as const) {
  test(`Media_ByEveryFormOfAddress_IsNotAskedFor_${name}`, async ({
    browser,
    browserName,
    playwright,
  }) => {
    const relaxed = () => playwright.firefox.launch({ firefoxUserPrefs: RELAXED });
    await eachSetting(browser, browserName, relaxed, async (page, setting) => {
      const trace = await craftedTrace(
        [
          ['H1', {}, 'hostile page'],
          ...MEDIA.map(([id, tag, src]) => [tag, { id, src, referrerpolicy: 'unsafe-url' }]),
          ['VIDEO', {}, ['SOURCE', { src: `${hosts.collector}/nested.webm` }]],
        ],
        'http://shop.test/',
        // The recorded page is elsewhere, so what is relative to it would be seen leaving.
        [['BASE', { href: 'http://based.media.example/' }], ...head],
      );
      const snapshot = await draw(page, hosts.open(hosts.viewerOrigin(), trace));
      for (const [id, , recorded, drawn = recorded] of MEDIA) {
        await expect(snapshot.locator(`#${id}`), id).toHaveAttribute('src', drawn);
      }
      await settle(page);

      expect(
        left().map(({ line }) => line),
        setting,
      ).toEqual([]);
      expect(hosts.hits, setting).toEqual([]);
    });
  });
}

test('Control_TheSameMediaElementsWithNoViewer_Leave', async ({ browser }) => {
  const page = await newPage(browser);
  await page.goto('http://based.media.example/');

  await page.setContent(
    `<video src="${hosts.collector}/video.mp4"></video>` +
      `<audio src="//away.media.example/audio.mp3"></audio>` +
      `<video><source src="source.webm"></video>` +
      `<video src="https://pw-blob--files.media.example/host.mp4"></video>`,
  );

  await expect.poll(() => hosts.hits).toContain('GET /video.mp4');
  await expect
    .poll(() => left().map(({ line }) => line))
    .toEqual(
      expect.arrayContaining([
        `GET ${AWAY}/audio.mp3`,
        'GET http://based.media.example/source.webm',
        'CONNECT pw-blob--files.media.example:443',
      ]),
    );
  await page.context().close();
});

/** A trace that tries every navigation and request a document has, each with the whole address as its referrer. */
function navigating(): Promise<Buffer> {
  const attributes = { referrerpolicy: 'unsafe-url' };
  return craftedTrace(
    [
      ['H1', {}, 'hostile page'],
      ['IMG', { src: `${AWAY}/image.png`, ...attributes }],
      ['VIDEO', { src: `${AWAY}/video.mp4`, ...attributes }],
      ['A', { id: 'link', href: `${AWAY}/link`, ping: `${AWAY}/ping`, ...attributes }, 'link'],
      ['A', { id: 'tab', href: `${AWAY}/tab`, target: '_blank', ...attributes }, 'new tab'],
      [
        'FORM',
        { action: `${AWAY}/form`, method: 'post' },
        ['BUTTON', { id: 'send', type: 'submit' }, 'send'],
      ],
    ],
    'http://shop.test/',
    [UNSAFE_URL, ['META', { 'http-equiv': 'refresh', content: `0;url=${AWAY}/refresh` }]],
  );
}

/**
 * The navigations the viewer's renderer and our policy stop a recorded page from making, started from outside them:
 * what a reader starts from the context menu, or a renderer that let one through, would carry the same referrer.
 */
const STAND_INS: Record<string, (address: string) => void> = {
  'location.assign': (address) => location.assign(address),
  'meta refresh': (address) => {
    const meta = document.createElement('meta');
    meta.httpEquiv = 'refresh';
    meta.content = `0;url=${address}`;
    document.head.append(meta);
  },
  'window.open': (address) => void window.open(address, '_blank'),
  // The renderer cancels a click on a link it can see; one in a closed shadow tree it cannot.
  'a link to a new tab': (address) => {
    const host = document.body.appendChild(document.createElement('div'));
    const link = host.attachShadow({ mode: 'closed' }).appendChild(document.createElement('a'));
    Object.assign(link, { href: address, target: '_blank', referrerPolicy: 'unsafe-url' });
    link.click();
  },
};

/** Nothing that left names the token, wherever in the request it could be. */
function expectNoToken(setting: string): void {
  for (const sent of left()) {
    expect(JSON.stringify(sent), `${setting}: ${sent.line}`).not.toContain(CONTENT_TOKEN);
  }
}

test('Token_WhateverASnapshotStarts_LeavesInNoRequest', async ({
  browser,
  browserName,
  playwright,
}) => {
  test.setTimeout(90_000);
  const relaxed = () => playwright.firefox.launch({ firefoxUserPrefs: RELAXED });
  await eachSetting(browser, browserName, relaxed, async (page, setting) => {
    const origin = hosts.viewerOrigin();
    const opened = hosts.open(origin, await navigating());
    const inline = await draw(page, opened);
    expect(inline.url(), setting).toContain('/snapshot/');
    expect(inline.url(), setting).not.toContain(CONTENT_TOKEN);
    const clicks = async (frame: Page | Frame) => {
      // Dispatched: Chromium's pointer click waits for a submit the policy then never lets start.
      for (const id of ['link', 'tab', 'send']) {
        await frame.locator(`#${id}`).dispatchEvent('click');
      }
      await settle(page);
    };
    await clicks(inline);
    expectNoToken(`${setting}, inline`);

    const [popout] = await Promise.all([
      page.waitForEvent('popup'),
      page.getByTitle(/new tab/i).click(),
    ]);
    await expect(
      popout.frameLocator('iframe').getByRole('heading', { name: 'hostile page' }),
    ).toBeVisible();
    const inPopout = popout.frames().filter((frame) => frame !== popout.mainFrame());
    expect(inPopout.map((frame) => frame.url()).join(), setting).not.toContain(CONTENT_TOKEN);
    await popout.close();

    // The snapshot opened on its own, where no frame policy of the viewer stands above it. The address is the one
    // the workbench builds, token and all.
    const full = new URL(inline.url());
    full.searchParams.set('trace', new URL(opened).searchParams.get('trace')!);
    const alone = await page.context().newPage();
    for (const [standIn, start] of Object.entries(STAND_INS)) {
      const slug = `${AWAY}/${standIn.replaceAll(/\W+/g, '-')}`;
      await alone.goto(full.href);
      await expect(alone.getByRole('heading', { name: 'hostile page' })).toBeVisible();
      expect(alone.url(), standIn).not.toContain(CONTENT_TOKEN);
      if (standIn === 'location.assign') {
        await clicks(alone);
      }

      await alone.evaluate(start, slug);
      const asked = () => left().find(({ line }) => line === `GET ${slug}`);
      // It did leave, carrying a referrer: the absence of the token below is not the absence of a request.
      await expect.poll(asked, { message: `${setting}: ${standIn}` }).toBeDefined();
      expect(asked()!.headers.referer, `${setting}: ${standIn}`).toContain(
        new URL(origin).hostname,
      );
      console.log(
        `${browserName} ${setting}, ${standIn}: ${asked()!.headers.referer!.replace(origin, '{viewer}')}`,
      );
      await settle(page);
    }
    expectNoToken(setting);
  });
});

test('Worker_OnTheFirstLoad_IsOursAndNothingIsDrawnWithoutIt', async ({ browser }) => {
  const trace = await navigating();
  const page = await newPage(browser);
  const origin = hosts.viewerOrigin();

  const snapshot = await draw(page, hosts.open(origin, trace));

  expect(await page.evaluate(() => navigator.serviceWorker.controller?.scriptURL)).toBe(
    `${origin}/sw.bundle.js`,
  );
  // Only our worker replaces the token in the address of a document.
  expect(new URL(snapshot.url()).searchParams.get('trace')).not.toContain(CONTENT_TOKEN);
  await page.context().close();

  const uncontrolled = await (await browser.newContext({ serviceWorkers: 'block' })).newPage();
  const second = hosts.viewerOrigin();
  const opened = hosts.open(second, trace);
  hosts.reads.length = 0;
  await uncontrolled.goto(opened);
  await settle(uncontrolled);
  await expect(uncontrolled.locator('iframe.snapshot-visible')).toHaveCount(0);
  expect(hosts.reads).toEqual([]);
  const address = `${second}/snapshot/call%401?${new URL(opened).searchParams}&phase=after`;
  const unanswered = uncontrolled.waitForResponse(address);
  // Chromium rejects a navigation answered by an empty 404; the response is what counts.
  await uncontrolled.goto(address).catch(() => undefined);
  expect((await unanswered).status()).toBe(404);
  await uncontrolled.context().close();
});

test('RecordedHeadersAndRedirects_ConnectNowhere', async ({ browser }) => {
  const page = await newPage(browser);
  const near = `http://127.0.0.1:${(hint.address() as AddressInfo).port}`;
  const links = [
    `<${near}>; rel=preconnect`,
    '<https://hint.media.example>; rel=preconnect',
    '<https://name.media.example>; rel=dns-prefetch',
  ].join(', ');
  const recorded = (name: string, over: Partial<CraftedFile>): CraftedFile => ({
    name,
    url: `http://shop.test/${name}`,
    mimeType: 'text/css',
    body: '',
    ...over,
  });
  const moved = (name: string) =>
    recorded(name, { status: 302, headers: { Location: `${AWAY}/${name}`, Link: links } });
  const trace = await craftedTrace(
    [
      ['H1', {}, 'hostile page'],
      ['IMG', { src: 'http://shop.test/moved.png' }],
    ],
    'http://shop.test/',
    [
      ['LINK', { rel: 'preconnect', href: near }],
      ['LINK', { rel: 'stylesheet', href: 'http://shop.test/hinting.css' }],
      ['LINK', { rel: 'stylesheet', href: 'http://shop.test/moved.css' }],
    ],
    [
      recorded('hinting.css', {
        body: 'h1 { color: rgb(0, 128, 0) }',
        headers: { Link: links },
      }),
      moved('moved.css'),
      moved('moved.png'),
    ],
  );
  const answered = page.waitForResponse('http://shop.test/hinting.css');

  const snapshot = await draw(page, hosts.open(hosts.viewerOrigin(), trace));

  // The answer that carries the header was drawn from, so the browser did read it.
  await expect(snapshot.getByRole('heading')).toHaveCSS('color', 'rgb(0, 128, 0)');
  // No engine is seen to act on the header of a worker's answer, so its absence is the proof.
  expect((await answered).headers()['link']).toBeUndefined();
  await settle(page);
  expect(hinted).toBe(0);
  expect(left().map(({ line }) => line)).toEqual([]);
  await page.context().close();
});

/** What a document asks for without a script: an image, a style sheet, a media file and a connection ahead. */
function reaching(kind: string): string {
  const near = `http://127.0.0.1:${(hint.address() as AddressInfo).port}`;
  if (kind === 'svg') {
    return (
      '<svg xmlns="http://www.w3.org/2000/svg" width="200" height="40">' +
      `<style>@import url("${AWAY}/svg.css");</style><text x="0" y="20">evil</text>` +
      `<image href="${AWAY}/svg.png" width="10" height="10"/></svg>`
    );
  }
  return (
    '<html xmlns="http://www.w3.org/1999/xhtml"><head>' +
    `<link rel="stylesheet" href="${AWAY}/${kind}.css"/><link rel="preconnect" href="${near}"/></head>` +
    `<body><h1>evil</h1><img src="${AWAY}/${kind}.png"/>` +
    `<video src="${AWAY}/${kind}.mp4" autoplay="autoplay" preload="auto"></video></body></html>`
  );
}

test('AnAttachmentOpenedAsADocument_LoadsNothing', async ({ browser, browserName }) => {
  const page = await newPage(browser);
  const file = (name: string, mimeType?: string): CraftedFile => ({
    name,
    body: reaching(name),
    ...(mimeType === undefined ? {} : { mimeType }),
    // With no type of its own the viewer's link keeps the tab and names no download.
    attachment: '',
  });
  const files = [
    file('xhtml', 'application/xhtml+xml'),
    file('svg', 'image/svg+xml'),
    // No recorded request names it, so it is served with no type and the browser guesses one.
    file('bare'),
  ];
  const trace = await craftedTrace([['H1', {}, 'hostile page']], 'http://shop.test/', [], files);

  for (const { name } of files) {
    // A viewer of its own for each: the one before has been left for the file it opened.
    const address = hosts.open(hosts.viewerOrigin(), trace);
    await draw(page, address);
    await page.getByRole('tab', { name: /Attachments/ }).click();
    const link = page
      .locator('.attachment-item', { hasText: name })
      .getByRole('link', { name: 'download' });
    const content = new URL(address).searchParams.get('trace')!;
    for (const read of [`file/resources/${name}`, 'closest-screenshot/call%401']) {
      const policy = await page.evaluate(
        async (url) => (await fetch(url)).headers.get('content-security-policy'),
        `${read}?${new URLSearchParams({ trace: content, phase: 'after' })}`,
      );
      expect(policy, read).toContain("sandbox; default-src 'none'");
    }

    await link.click();

    // Only Chromium names the page a navigation came from, which the packaged worker needs to answer it.
    await expect(page.locator(':root'), name).toContainText(
      browserName === 'chromium' ? 'evil' : 'Sub-resource without a client',
    );
    expect(page.url(), name).not.toContain(CONTENT_TOKEN);
    await settle(page);
    expect(
      left().map(({ line }) => line),
      name,
    ).toEqual([]);
    expect(hinted, name).toBe(0);
  }
  await page.context().close();
});
