import { text } from 'node:stream/consumers';

import { expect, test, type BrowserContext, type Page } from '@playwright/test';

import { realPlaywrightTrace, startTraceHosts, type TraceHosts } from './trace-hosts.support';

let hosts: TraceHosts;
let trace: Buffer;

test.beforeAll(async () => {
  hosts = await startTraceHosts();
  trace = realPlaywrightTrace(hosts.collector);
});

test.afterAll(async () => {
  await hosts.close();
});

/** The page's one inline script runs only when the viewer is opened from `file:`, so the policy keeps it out. */
const FILE_FALLBACK = /^script-src-elem inline .*\/index\.html/;

/** Every refusal of the policy, in any frame of any page of the context. */
async function refusals(context: BrowserContext): Promise<string[]> {
  const refused: string[] = [];
  await context.exposeFunction('policyRefused', (violation: string) => refused.push(violation));
  await context.addInitScript(() => {
    addEventListener('securitypolicyviolation', (event) => {
      void (window as unknown as { policyRefused(violation: string): void }).policyRefused(
        `${event.effectiveDirective} ${event.blockedURI} ${location.href.split('?')[0]}`,
      );
    });
  });
  return refused;
}

/** Each thing of the recorded page that the snapshot can only have from the file, through our worker's policy. */
async function drawnWhole(page: Page): Promise<void> {
  const snapshot = page.frameLocator('iframe.snapshot-visible');
  const within = { timeout: 5_000 };
  await expect(snapshot.getByRole('heading', { name: 'total 40' }), 'style sheet').toHaveCSS(
    'color',
    'rgb(0, 128, 0)',
    within,
  );
  await expect(snapshot.getByRole('img', { name: 'logo' }), 'image').toHaveJSProperty(
    'naturalWidth',
    1,
    within,
  );
  await expect
    .poll(
      () =>
        snapshot
          .locator('h1')
          .evaluate(() => [...document.fonts].find((face) => face.family === 'shop')?.status),
      { message: 'font', ...within },
    )
    .toBe('loaded');
  await expect(snapshot.frameLocator('iframe').locator('h2'), 'child frame').toHaveText(
    'inner frame',
    within,
  );
}

/** Every view of the viewer that loads something of its own. */
async function walk(page: Page, url: string, shot?: string): Promise<void> {
  await page.goto(url);
  await page
    .getByText(/toHaveText/)
    .first()
    .click();
  const heading = page
    .frameLocator('iframe.snapshot-visible')
    .getByRole('heading', { name: 'total 40' });
  await expect(heading).toBeVisible({ timeout: 15_000 });
  await drawnWhole(page);

  await page.getByRole('tab', { name: /Network/ }).click();
  await page.getByText('logo.gif', { exact: true }).first().click();
  await expect(page.getByText('Request Headers').first()).toBeVisible();
  await page.getByRole('tab', { name: /^Response/ }).click();
  await expect(page.locator('img[src^="data:image/gif"]').first()).toBeVisible();
  await page.getByRole('tab', { name: /Source/ }).click();
  await expect(page.getByText('checkout discount is applied').first()).toBeVisible();
  await page.getByRole('tab', { name: /Attachments/ }).click();
  await expect(page.getByText('receipt').first()).toBeVisible();
  await page.getByRole('tab', { name: /Console/ }).click();
  await expect(page.getByText('cart ready')).toBeVisible();
  if (shot) {
    await page.screenshot({ path: shot });
  }

  const [popout] = await Promise.all([
    page.waitForEvent('popup'),
    page
      .getByRole('button', { name: /new tab/i })
      .or(page.getByTitle(/new tab/i))
      .first()
      .click(),
  ]);
  await expect(
    popout.frameLocator('iframe').getByRole('heading', { name: 'total 40' }),
  ).toBeVisible({
    timeout: 15_000,
  });
  await popout.close();
}

test('RealTrace_OpenedByItsAddress_DrawsEveryViewAndLoadsNothingElse', async ({
  page,
  context,
}) => {
  const refused = await refusals(context);
  hosts.reads.length = 0;

  await walk(
    page,
    hosts.open(hosts.viewerOrigin(), trace),
    `${process.env['S821_SHOTS'] ?? 'test-results'}/trace-${test.info().project.name}.png`,
  );

  expect(refused.filter((violation) => !FILE_FALLBACK.test(violation))).toEqual([]);
  // The shop's address is a live server here: the snapshot's page, style, image and fetch all came from the file.
  expect(hosts.hits).toEqual([]);
  // The viewer reads the whole file once: no range, no second read of an address that lives 60 seconds.
  expect(hosts.reads).toEqual(['GET whole']);
});

/**
 * What the packaged worker answers a navigation by when the browser does not name the page it came from. It does so
 * without our worker in front of it too; a viewer upgrade that stops doing it fails the proof below.
 */
const NO_CLIENT = 'Sub-resource without a client';

test('RealTrace_AttachmentLinks_AnswerAsThePackagedViewerDoes', async ({ page, browserName }) => {
  await page.goto(hosts.open(hosts.viewerOrigin(), trace));
  await page
    .getByText(/toHaveText/)
    .first()
    .click();
  await page.getByRole('tab', { name: /Attachments/ }).click();

  // The preview in the tab is a read of the viewer page, so the image itself arrives in every engine.
  await expect(page.locator('.attachment-item img').first()).toHaveJSProperty('naturalWidth', 1);
  const [image] = await Promise.all([
    page.waitForEvent('popup'),
    page.getByRole('link', { name: 'receipt', exact: true }).click(),
  ]);
  await expect(image.locator('body')).toHaveText(NO_CLIENT);
  await image.close();

  const link = page
    .locator('.attachment-item', { hasText: 'order' })
    .getByRole('link', { name: 'download' });
  if (browserName === 'chromium') {
    const [download] = await Promise.all([page.waitForEvent('download'), link.click()]);
    expect(await text(await download.createReadStream())).toBe('order 42, total 40');
  } else {
    await link.click();
    await expect(page.locator('body')).toHaveText(NO_CLIENT);
  }
});

/** Every source the policy allows beyond `default-src 'none'`, and the part of the viewer that needs it. */
const NEEDED: readonly [directive: string, source: string, neededBy: string, engine?: string][] = [
  ['script-src', "'self'", 'the viewer itself and its Service Worker'],
  ['style-src', "'self'", 'the style sheets'],
  ['style-src', "'unsafe-inline'", 'the styles the source and log editors set while they run'],
  ['img-src', "'self'", 'the icons and the screenshots of the film strip'],
  ['img-src', 'data:', 'the preview of an image from the network log'],
  ['font-src', "'self'", 'the icon font'],
  ['frame-src', "'self'", 'the page snapshots'],
  ['frame-src', 'data:', 'the blank snapshot drawn before an action is chosen'],
  ['worker-src', "'self'", 'the Service Worker that reads the trace'],
  ['manifest-src', "'self'", 'the web app manifest the page links, which WebKit reads', 'webkit'],
  ['connect-src', "'self'", 'the reads of the loaded trace from the Service Worker'],
  ['connect-src', '{content}', 'the read of the trace from the content origin'],
];

function without(policy: string, directive: string, source: string): string {
  return policy
    .split('; ')
    .map((part) =>
      part.startsWith(`${directive} `)
        ? part
            .split(' ')
            .filter((word) => word !== source)
            .join(' ')
        : part,
    )
    .join('; ');
}

for (const [directive, source, neededBy, engine = 'chromium'] of NEEDED) {
  test(`Policy_Without_${directive}_${source.replaceAll(/\W/g, '')}_Breaks ${neededBy}`, async ({
    page,
    context,
    browserName,
  }) => {
    test.skip(browserName !== engine, `the case is shown in ${engine}`);
    const refused = await refusals(context);
    context.setDefaultTimeout(8_000);
    hosts.policy = (policy) =>
      without(policy, directive, source === '{content}' ? hosts.content : source);

    try {
      const outcome = await walk(page, hosts.open(hosts.viewerOrigin(), trace)).then(
        () => 'drawn',
        () => 'broken',
      );
      const missed = refused.filter(
        (violation) => violation.startsWith(directive) && !FILE_FALLBACK.test(violation),
      );
      console.log(`${directive} ${source}: ${outcome}, ${missed[0] ?? 'no refusal'}`);
      expect(outcome === 'broken' || missed.length > 0).toBe(true);
    } finally {
      hosts.policy = (policy) => policy;
    }
  });
}

/**
 * The sources of our worker's snapshot policy that are more than the viewer's own origin and inline data, or that a
 * recorded page needs, and what of the page is lost without each. The addresses are the recorded ones: the worker
 * answers them from the file, and the proofs above show none of them reaching the shop.
 */
const SNAPSHOT_NEEDED: readonly [directive: string, source: string, lost: string][] = [
  ['style-src', 'http:', 'style sheet'],
  ['img-src', 'http:', 'image'],
  ['font-src', 'http:', 'font'],
  ['frame-src', "'self'", 'child frame'],
  ['base-uri', 'http:', 'style sheet'],
];

for (const [directive, source, lost] of SNAPSHOT_NEEDED) {
  test(`SnapshotPolicy_Without_${directive}_${source.replaceAll(/\W/g, '')}_Loses the ${lost}`, async ({
    page,
  }) => {
    let removed = false;
    hosts.worker = (worker) =>
      worker
        .split('\n')
        .map((line) => {
          if (!new RegExp(`^\\s*["']${directive} `).test(line)) {
            return line;
          }
          removed = true;
          return line.replace(` ${source}`, '');
        })
        .join('\n');

    try {
      await page.goto(hosts.open(hosts.viewerOrigin(), trace));
      await page
        .getByText(/toHaveText/)
        .first()
        .click();
      await expect(
        page.frameLocator('iframe.snapshot-visible').getByRole('heading', { name: 'total 40' }),
      ).toBeVisible({ timeout: 15_000 });

      await expect(drawnWhole(page)).rejects.toThrow(lost);
      expect(removed).toBe(true);
    } finally {
      hosts.worker = (worker) => worker;
    }
  });
}
