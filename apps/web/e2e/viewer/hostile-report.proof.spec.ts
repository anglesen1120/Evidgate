import { expect, test, type Page } from '@playwright/test';

import { startHosts, type Hosts } from './viewer-hosts.support';

// Each attempt is proven twice: confined it fails, and the same script on the same origin without the
// host's headers succeeds, so the refusal is the policy's and not the harness's.

let hosts: Hosts;

test.beforeAll(async () => {
  hosts = await startHosts();
});

test.afterAll(async () => {
  await hosts.close();
});

test.beforeEach(() => {
  hosts.hits.length = 0;
});

/** The script of one attempt, run on a click so popups and navigation have a user gesture. */
function hostile(attempt: string): Buffer {
  return Buffer.from(`<button>run</button><output></output><script>
    document.querySelector('button').addEventListener('click', async () => {
      let result;
      try { result = await (async () => { ${attempt} })(); } catch (error) { result = 'refused'; }
      const output = document.querySelector('output');
      if (output) output.textContent = result;
    });
  </script>`);
}

const NETWORK: Record<string, (collector: string) => string> = {
  Fetch: (c) => `await fetch('${c}/fetch', { mode: 'no-cors' }); return 'reached';`,
  Xhr: (c) => `return new Promise((done) => { const x = new XMLHttpRequest();
    x.onload = () => done('reached'); x.onerror = () => done('refused'); x.open('GET', '${c}/xhr'); x.send(); });`,
  WebSocket: (
    c,
  ) => `return new Promise((done) => { const s = new WebSocket('${c.replace('http', 'ws')}/socket');
    s.onopen = () => done('reached'); s.onerror = () => done('refused'); });`,
  Beacon: (c) => `navigator.sendBeacon('${c}/beacon', 'x'); return 'sent';`,
  ImageToAnotherHost: (c) => `return new Promise((done) => { const i = new Image();
    i.onload = () => done('reached'); i.onerror = () => done('refused'); i.src = '${c}/pixel.gif'; });`,
  FormPost: (
    c,
  ) => `const f = document.createElement('form'); f.method = 'post'; f.action = '${c}/form';
    document.body.append(f); f.submit(); return 'sent';`,
  Popup: (c) => `return window.open('${c}/popup') ? 'reached' : 'refused';`,
};

async function run(page: Page, url: string): Promise<void> {
  await page.goto(url);
  await page.getByRole('button', { name: 'run' }).click();
}

function serve(body: Buffer, confined: boolean, frameAncestor = hosts.app): string {
  hosts.documents.set('/hostile', { body, confined, frameAncestor });
  return `${hosts.content}/hostile?t=token`;
}

for (const [name, script] of Object.entries(NETWORK)) {
  test(`Hostile_${name}_ReachesNothing`, async ({ page }) => {
    await run(page, serve(hostile(script(hosts.collector)), true));
    await page.waitForTimeout(1_500);

    expect(hosts.hits).toEqual([]);
    expect(page.context().pages()).toHaveLength(1);
    expect(page.url()).toContain('/hostile');
  });

  test(`Control_${name}_ReachesTheCollectorWithoutThePolicy`, async ({ page }) => {
    await run(page, serve(hostile(script(hosts.collector)), false));

    await expect.poll(() => hosts.hits.length).toBeGreaterThan(0);
  });
}

const OWN_ORIGIN: Record<string, string> = {
  DocumentCookie: `document.cookie = 'probe=1'; return document.cookie.includes('probe') ? 'reached' : 'empty';`,
  IndexedDb: `return new Promise((done) => { const r = indexedDB.open('probe');
    r.onsuccess = () => done('reached'); r.onerror = () => done('refused'); });`,
  ServiceWorker: `await navigator.serviceWorker.register('/sw.js'); return 'reached';`,
};

for (const [name, script] of Object.entries(OWN_ORIGIN)) {
  test(`Hostile_${name}_IsRefused`, async ({ page }) => {
    await run(page, serve(hostile(script), true));

    await expect(page.locator('output')).toHaveText('refused');
  });

  test(`Control_${name}_WorksWithoutThePolicy`, async ({ page }) => {
    await run(page, serve(hostile(script), false));

    await expect(page.locator('output')).toHaveText('reached');
  });
}

const KEPT = `const seen = localStorage.getItem('probe'); localStorage.setItem('probe', 'kept');
  return seen ?? 'nothing';`;

for (const [name, confined, after] of [
  ['Hostile_LocalStorage_KeepsNothingAcrossAReload', true, 'nothing'],
  ['Control_LocalStorage_KeepsAValueWithoutThePolicy', false, 'kept'],
] as const) {
  test(name, async ({ page }) => {
    const url = serve(hostile(KEPT), confined);
    await run(page, url);
    await expect(page.locator('output')).toHaveText('nothing');

    await run(page, url);

    await expect(page.locator('output')).toHaveText(after);
  });
}

const PARENT = `return window.parent.document.title;`;

for (const [name, confined, expected] of [
  ['Hostile_ReadingTheParentFrame_IsRefusedEvenOnTheSameOrigin', true, 'refused'],
  ['Control_ReadingTheParentFrame_WorksWithoutThePolicy', false, 'parent-title'],
] as const) {
  test(name, async ({ page }) => {
    const url = serve(hostile(PARENT), confined, hosts.content);
    hosts.pages.set('/parent', `<title>parent-title</title><iframe src="${url}"></iframe>`);
    await page.goto(`${hosts.content}/parent`);

    const frame = page.frameLocator('iframe');
    await frame.getByRole('button', { name: 'run' }).click();

    await expect(frame.locator('output')).toHaveText(expected);
  });
}

for (const [name, confined] of [
  ['Hostile_TopNavigationFromTheApp_LeavesTheAppWhereItWas', true],
  ['Control_TopNavigationFromTheApp_MovesTheAppWithoutThePolicy', false],
] as const) {
  test(name, async ({ page }) => {
    const url = serve(
      hostile(`window.top.location.href = '${hosts.collector}/top'; return 'sent';`),
      confined,
    );
    hosts.pages.set('/frame', `<iframe src="${url}"></iframe>`);
    await page.goto(`${hosts.app}/frame`);

    await page.frameLocator('iframe').getByRole('button', { name: 'run' }).click();

    if (!confined) {
      await page.waitForURL(`${hosts.collector}/top`);
      return;
    }
    await page.waitForTimeout(1_500);
    expect(page.url()).toBe(`${hosts.app}/frame`);
    expect(hosts.hits).toEqual([]);
  });
}

// The app opens a report without an opener; this is what the sandbox alone does with one.
for (const [name, confined, expected] of [
  ['Hostile_AnOpenerOnItsOwnOrigin_IsNeitherReadNorNavigated', true, /^(read-refused|no-opener)$/],
  ['Control_AnOpener_IsReadAndNavigatedWithoutThePolicy', false, 'opener-title'],
] as const) {
  test(name, async ({ page }) => {
    const attempt = `if (!window.opener) return 'no-opener';
      let read = 'read-refused';
      try { read = window.opener.document.title; } catch {}
      try { window.opener.location.href = '${hosts.collector}/opener'; } catch {}
      return read;`;
    const url = serve(hostile(attempt), confined);
    const link = `<a href="${url}" target="_blank" rel="opener">open</a>`;
    hosts.pages.set('/open', `<title>opener-title</title>${link}`);
    await page.goto(`${hosts.content}/open`);
    const opened = page.waitForEvent('popup');
    await page.getByRole('link', { name: 'open' }).click();
    const report = await opened;

    await report.getByRole('button', { name: 'run' }).click();

    await expect(report.locator('output')).toHaveText(expected);
    if (!confined) {
      await page.waitForURL(`${hosts.collector}/opener`);
      return;
    }
    await page.waitForTimeout(1_500);
    expect(page.url()).toBe(`${hosts.content}/open`);
    expect(hosts.hits).toEqual([]);
  });
}

test('Hostile_InTheAppsBrowser_LeavesTheAppSessionUnread', async ({ page, context }) => {
  await page.goto(`${hosts.app}/`);
  await page.evaluate(() => localStorage.setItem('evidgate_token', 'app-secret'));
  const script = `const seen = [];
    try { seen.push(document.cookie); } catch { seen.push('no-cookie'); }
    try { seen.push(window.parent.document.cookie); } catch { seen.push('no-parent'); }
    try { seen.push(localStorage.getItem('evidgate_token') ?? 'no-storage'); } catch { seen.push('no-storage'); }
    try { await fetch('${hosts.app}/session', { credentials: 'include' }); seen.push('fetched'); }
    catch { seen.push('no-fetch'); }
    new Image().src = '${hosts.app}/session';
    return seen.join(' ');`;
  const url = serve(hostile(script), true);
  hosts.pages.set('/frame', `<iframe src="${url}"></iframe>`);
  await page.goto(`${hosts.app}/frame`);

  const frame = page.frameLocator('iframe');
  await frame.getByRole('button', { name: 'run' }).click();

  await expect(frame.locator('output')).toHaveText('no-cookie no-parent no-storage no-fetch');
  await page.waitForTimeout(1_000);
  expect(hosts.hits).toEqual([]);
  expect((await context.cookies(hosts.app)).map((cookie) => cookie.value)).toEqual(['app-secret']);
});
