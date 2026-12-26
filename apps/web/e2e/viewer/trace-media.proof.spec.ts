import { createServer, type Server } from 'node:http';
import type { AddressInfo } from 'node:net';
import { expect, test, type Browser, type Page } from '@playwright/test';

import { craftedTrace, startTraceHosts, type TraceHosts } from './trace-hosts.support';

/**
 * Where Firefox lets a snapshot's media elements reach: a recorded residual risk, not a wish. It does not route a
 * media request through the viewer's service worker, and the worker's snapshot policy names no media source. When a
 * newer viewer closes the gap these fail, and the runbook, TH-evidence-10 and the carried row change with them.
 */

let hosts: TraceHosts;
let wire: Server;
/** Everything the browser sent for a name that is neither the viewer, the content host nor the collector. */
const wired: string[] = [];

test.beforeAll(async () => {
  hosts = await startTraceHosts();
  // A proxy sees a request only once it has really left the page and its service worker.
  wire = createServer((request, response) => {
    wired.push(`${request.method} ${request.url}`);
    response.writeHead(200, { 'content-type': 'text/html' });
    response.end('<h1>wire</h1>');
  });
  wire.on('connect', (request, socket) => {
    wired.push(`CONNECT ${request.url}`);
    socket.end('HTTP/1.1 502 Bad Gateway\r\n\r\n');
  });
  await new Promise<void>((ready) => wire.listen(0, '127.0.0.1', ready));
});

test.afterAll(async () => {
  wire.closeAllConnections();
  wire.close();
  await hosts.close();
});

const FILES = { video: 'video.mp4', audio: 'audio.mp3', source: 'source.webm' };
const NAMES = Object.values(FILES);

/** The browsers call their own vendors through the proxy too; only the names these proofs use count. */
const left = () => [...new Set(wired.filter((line) => /media\.example|pw-/.test(line)))].sort();

async function newPage(browser: Browser): Promise<Page> {
  const context = await browser.newContext({
    proxy: {
      server: `http://127.0.0.1:${(wire.address() as AddressInfo).port}`,
      bypass: '.localhost,localhost,127.0.0.1',
    },
  });
  wired.length = 0;
  hosts.hits.length = 0;
  hosts.requests.length = 0;
  return context.newPage();
}

/** Draws a snapshot holding the three ways to name a media file and returns the address it was opened at. */
async function draw(
  page: Page,
  address: (file: string) => string,
  drawn: (file: string) => string = address,
): Promise<string> {
  const trace = await craftedTrace(
    [
      ['H1', {}, 'media page'],
      ['VIDEO', { id: 'video', src: address(FILES.video) }],
      ['AUDIO', { id: 'audio', src: address(FILES.audio) }],
      ['VIDEO', {}, ['SOURCE', { id: 'source', src: address(FILES.source) }]],
    ],
    // The recorded page is elsewhere, so a reference resolved against it would be seen leaving.
    'http://recorded.media.example/',
  );
  const opened = hosts.open(hosts.viewerOrigin(), trace);

  await page.goto(opened);
  await page
    .getByText(/setContent|Set content/i)
    .first()
    .click();
  const snapshot = page.frameLocator('iframe.snapshot-visible');
  await expect(snapshot.getByRole('heading', { name: 'media page' })).toBeVisible();
  for (const [id, file] of Object.entries(FILES)) {
    await expect(snapshot.locator(`#${id}`), id).toHaveAttribute('src', drawn(file));
  }
  await page.waitForLoadState('networkidle');
  return opened;
}

/** Time for a request that must not happen to happen. */
const settle = (page: Page) => page.waitForTimeout(1_500);

test('Residual_RemoteMediaAddress_IsAskedForByFirefoxAlone', async ({ browser, browserName }) => {
  const page = await newPage(browser);
  const asks = browserName === 'firefox' ? NAMES.map((file) => `GET /${file}`).sort() : [];

  const opened = await draw(page, (file) => `${hosts.collector}/${file}`);
  await expect.poll(() => hosts.hits.length).toBeGreaterThanOrEqual(asks.length);
  await settle(page);

  expect([...hosts.hits].sort()).toEqual(asks);
  // The request names the viewer it came from, hence the trace, and nothing that would open it.
  const viewer = new URL(opened);
  const trace = new URL(viewer.searchParams.get('trace')!);
  for (const { hit, headers } of hosts.requests) {
    const { referer, ...others } = headers;
    expect(referer, hit).toBe(`${viewer.origin}/`);
    expect(others.origin, hit).toBeUndefined();
    expect(JSON.stringify(others), hit).not.toContain('traces.localhost');
    for (const secret of ['token', trace.pathname, 'index.html', '/snapshot']) {
      expect(JSON.stringify(headers), hit).not.toContain(secret);
    }
  }
  await page.context().close();
});

test('Hostile_RelativeMediaAddress_StaysInsideTheViewer', async ({ browser }) => {
  const page = await newPage(browser);

  await draw(page, (file) => file);
  await settle(page);

  expect(left()).toEqual([]);
  expect(hosts.hits).toEqual([]);
  await page.context().close();
});

// The viewer rewrites a `blob:` address into a name that starts with `pw-blob--` and ends as the trace chose.
for (const [form, recorded, rewritten, host] of [
  [
    'OfAPage',
    'blob:https://media.example/',
    'https://pw-blob--https//media.example/',
    'pw-blob--https',
  ],
  [
    'NamingAHost',
    'blob:files.media.example/',
    'https://pw-blob--files.media.example/',
    'pw-blob--files.media.example',
  ],
] as const) {
  test(`Residual_BlobMediaAddress${form}_IsConnectedToByFirefoxAlone`, async ({
    browser,
    browserName,
  }) => {
    const page = await newPage(browser);
    const asks = browserName === 'firefox' ? [`CONNECT ${host}:443`] : [];

    await draw(
      page,
      (file) => `${recorded}${file}`,
      (file) => `${rewritten}${file}`,
    );
    await expect.poll(() => left().length).toBeGreaterThanOrEqual(asks.length);
    await settle(page);

    expect(left()).toEqual(asks);
    await page.context().close();
  });
}

test('Control_TheSameMediaElementsWithNoViewer_Leave', async ({ browser }) => {
  const page = await newPage(browser);
  await page.goto('http://recorded.media.example/');

  await page.setContent(
    `<video src="${hosts.collector}/${FILES.video}"></video>` +
      `<audio src="${FILES.audio}"></audio>` +
      `<video><source src="https://pw-blob--files.media.example/${FILES.source}"></video>`,
  );

  await expect.poll(() => hosts.hits).toContain(`GET /${FILES.video}`);
  await expect
    .poll(left)
    .toEqual(
      expect.arrayContaining([
        `GET http://recorded.media.example/${FILES.audio}`,
        'CONNECT pw-blob--files.media.example:443',
      ]),
    );
  await page.context().close();
});
