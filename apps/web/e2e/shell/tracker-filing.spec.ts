// Filing a bug from a failed manual result: the keyboard path in both locales, the preview shown in
// full, one create call per confirmed press, a changed preview, the permission and connection gates,
// and nothing of the issue left behind in the browser.
import { expect, test, type ConsoleMessage, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { grant } from './manual-runs.support';
import {
  announcer,
  CONNECTIONS,
  createCount,
  dialog,
  dismiss,
  entry,
  filingCalls,
  keysOf,
  openDialog,
  openFailedResult,
  openPreview,
  primary,
  tabTo,
} from './tracker-filing.support';
import { LOCALES, type ShellLocale } from './support';

const WORDS: Readonly<
  Record<
    ShellLocale,
    {
      entry: string;
      choose: string;
      building: string;
      ready: string;
      changed: string;
      fileIn: (p: string) => string;
      createIn: (p: string) => string;
      created: (key: string) => string;
      alreadyFiled: (key: string) => string;
      neutral: (key: string) => string;
      nothingSentYet: RegExp;
    }
  >
> = {
  en: {
    entry: 'File a bug',
    choose: 'Where should this bug be filed?',
    building: 'Building the preview…',
    ready: 'Preview ready. Nothing has been sent.',
    changed: 'The text changed since you last saw it',
    fileIn: (p) => `File in ${p}`,
    createIn: (p) => `Create bug in ${p}`,
    created: (key) => `Bug created: ${key}`,
    alreadyFiled: (key) => `Already filed as ${key}. No new issue was created.`,
    neutral: (key) => `This result is filed as ${key}.`,
    nothingSentYet: /Nothing was sent/,
  },
  vi: {
    entry: 'Tạo lỗi',
    choose: 'Tạo lỗi này ở đâu?',
    building: 'Đang tạo bản xem trước…',
    ready: 'Bản xem trước đã sẵn sàng. Chưa có gì được gửi.',
    changed: 'Nội dung đã thay đổi so với lần bạn xem trước',
    fileIn: (p) => `Tạo trong ${p}`,
    createIn: (p) => `Tạo lỗi trong ${p}`,
    created: (key) => `Đã tạo lỗi: ${key}`,
    alreadyFiled: (key) => `Đã được tạo trước đó: ${key}. Không tạo thêm issue mới.`,
    neutral: (key) => `Kết quả này đã được tạo thành lỗi ${key}.`,
    nothingSentYet: /Chưa có gì được gửi/,
  },
};

for (const locale of LOCALES) {
  test(`keyboard only: choose a connection, preview, confirm, linked (${locale})`, async ({
    page,
  }) => {
    const words = WORDS[locale];
    await openFailedResult(page, { locale, connections: CONNECTIONS.both, create: 'linked' });

    await page.locator('[data-case-heading]').focus();
    await tabTo(page, entry(page));
    await expect(entry(page)).toHaveText(words.entry);
    await expect(entry(page)).toHaveAttribute('aria-haspopup', 'dialog');
    await page.keyboard.press('Enter');

    await expect(dialog(page)).toContainText(words.choose);
    const jira = dialog(page).getByRole('button', { name: words.fileIn('Jira Cloud') });
    await expect(jira).toBeFocused();
    await page.keyboard.press('Enter');

    const preview = dialog(page).locator('app-filing-preview');
    await expect(preview).toBeFocused();
    await expect(announcer(page)).toHaveText(words.ready);
    expect(await createCount(page), 'nothing is sent by previewing').toBe(0);

    await tabTo(page, primary(page));
    await expect(primary(page)).toHaveText(words.createIn('Jira Cloud'));
    await page.keyboard.press('Enter');

    const message = dialog(page).locator('[data-filing-message]');
    await expect(message).toBeFocused();
    await expect(message).toContainText(words.created('PAY-601'));
    await expect(announcer(page)).toHaveText(words.created('PAY-601'));
    expect(await createCount(page)).toBe(1);

    await tabTo(page, dismiss(page));
    await page.keyboard.press('Enter');
    await expect(dialog(page)).toHaveCount(0);
    await expect(entry(page)).toBeFocused();
  });
}

// Whatever state a test ends in is one a person can be left in, so it is scanned too.
test.afterEach(async ({ page }) => {
  // A tall window keeps the sticky result bar off controls a reader would scroll to.
  await page.setViewportSize({ width: 1280, height: 1600 });
  await expectNoA11yViolations(page, test.info().title);
});

test('the preview shows every block of the document, in order, before anything is sent', async ({
  page,
}) => {
  await openPreview(page);
  const description = dialog(page).locator('[data-filing-description]');
  await expect(description.locator('h4')).toHaveText([
    'Steps',
    'Expected',
    'Test data',
    'Actual',
    'Environment',
    'Build',
  ]);
  await expect(description.locator('p').first()).toBeVisible();
  await expect(dialog(page).locator('[data-filing-title]')).not.toBeEmpty();
  await expect(dialog(page).locator('[data-filing-link]')).toContainText(
    'https://evidgate.example/orgs/-/projects/',
  );
  await expect(dialog(page).locator('[data-filing-escaped]')).toHaveCount(0);
  await expect(dialog(page).locator('a[href*="evidgate.example"]')).toHaveCount(0);
  expect(await createCount(page)).toBe(0);
});

test('markup characters of the result are text, never elements', async ({ page }) => {
  await openPreview(page, { preview: 'markup' });
  await expect(dialog(page).locator('[data-filing-title]')).toHaveText(
    '<script>alert("x")</script> [link](javascript:alert(1)) **bold** `code`',
  );
  await expect(dialog(page).locator('[data-filing-description]')).toContainText(
    'see [details](javascript:alert(1)) and <iframe src=x>',
  );
  await expect(dialog(page).locator('script, iframe, a[href^="javascript:"]')).toHaveCount(0);
});

test('bidi and control characters are shown as code points', async ({ page }) => {
  await openPreview(page, { preview: 'bidi' });
  const text = await dialog(page).locator('app-filing-preview').innerText();
  for (const code of ['202E', '2066', '2069', '200B', '200D', '0007', '202C']) {
    expect(text).toContain(`⟨U+${code}⟩`);
  }
  expect(text).not.toMatch(/[\u0007\u200B\u200D\u202A-\u202E\u2066-\u2069]/);
  await expect(dialog(page).locator('[data-filing-escaped]')).toBeVisible();
});

test('a description of about 10 kB is shown whole and the dialog body scrolls', async ({
  page,
}) => {
  await openPreview(page, { preview: 'large' });
  const description = dialog(page).locator('[data-filing-description]');
  const paragraphs = description.locator('p');
  const lines = await paragraphs.allInnerTexts();
  expect(lines.join('\n').length).toBeGreaterThanOrEqual(10_000);
  const numbered = lines.filter((line) => /^\d+\. 2026-12-01T08/.test(line));
  expect(numbered.length).toBeGreaterThan(80);
  expect(numbered.at(-1)).toMatch(new RegExp(`^${numbered.length}\\. `));

  const clipped = await description.evaluate((node) => {
    const style = getComputedStyle(node);
    return node.scrollHeight > node.clientHeight + 1 || style.maxHeight !== 'none';
  });
  expect(clipped, 'the description is neither clipped nor its own scroll box').toBe(false);
  const scroller = page.locator('hlm-dialog-content');
  expect(await scroller.evaluate((node) => node.scrollHeight > node.clientHeight)).toBe(true);
  await paragraphs.last().scrollIntoViewIfNeeded();
  await expect(paragraphs.last()).toBeInViewport();
  await expect(primary(page)).toBeInViewport();
  await expect(dialog(page).getByRole('heading', { level: 2 })).toBeInViewport();
});

test('a double press sends one create call with one Idempotency-Key', async ({ page }) => {
  await openPreview(page, { extra: ['fixture.latency=700'] });
  await primary(page).focus();
  await page.keyboard.press('Enter');
  await page.keyboard.press('Enter');
  await expect(primary(page)).toHaveAttribute('aria-busy', 'true');
  await page.keyboard.press('Escape');
  await expect(dialog(page)).toBeVisible();
  await expect(dialog(page).locator('[data-filing-message]')).toContainText('PAY-601', {
    timeout: 15_000,
  });
  const { creates } = await filingCalls(page);
  expect(creates).toHaveLength(1);
  expect(keysOf(creates)[0]).toEqual(expect.any(String));
});

for (const locale of LOCALES) {
  test(`a lost answer is checked with the same key and gives one filing (${locale})`, async ({
    page,
  }) => {
    await openPreview(page, { locale, create: 'lost' });
    await primary(page).click();
    const message = dialog(page).locator('[data-filing-message]');
    await expect(message).toBeFocused();
    await tabTo(page, primary(page));
    await page.keyboard.press('Enter');

    await expect(message).toContainText(WORDS[locale].neutral('PAY-601'));
    await expect(message).not.toContainText(WORDS[locale].alreadyFiled('PAY-601'));
    const { creates } = await filingCalls(page);
    expect(creates).toHaveLength(2);
    const keys = keysOf(creates);
    expect(keys[0]).not.toBeNull();
    expect(keys[1]).toBe(keys[0]);
  });

  test(`a result someone filed first reads as already filed (${locale})`, async ({ page }) => {
    await openPreview(page, { locale, create: 'already-filed' });
    await primary(page).click();
    const message = dialog(page).locator('[data-filing-message]');
    await expect(message).toContainText(WORDS[locale].alreadyFiled('PAY-601'));
    await expect(announcer(page)).toHaveText(WORDS[locale].alreadyFiled('PAY-601'));
    await expect(message).not.toContainText(WORDS[locale].created('PAY-601'));
    expect(await createCount(page)).toBe(1);
  });

  test(`a preview that changed while open needs a new confirmation (${locale})`, async ({
    page,
  }) => {
    const words = WORDS[locale];
    await openPreview(page, { locale, create: 'preview-changed-once' });
    await primary(page).click();

    const warning = dialog(page).locator('[data-filing-changed]');
    await expect(warning).toContainText(words.changed);
    await expect(warning).toContainText(words.nothingSentYet);
    await expect(warning).toBeFocused();
    await expect(dialog(page).locator('[data-filing-description]')).toContainText(
      'The result was corrected after the first preview.',
    );
    await page.waitForTimeout(500);
    expect(await createCount(page), 'nothing more is sent without a confirmation').toBe(1);

    await primary(page).click();
    await expect(dialog(page).locator('[data-filing-message]')).toContainText(
      words.created('PAY-601'),
    );
    const { creates, previews } = await filingCalls(page);
    expect(creates).toHaveLength(2);
    expect(previews).toHaveLength(2);
    const [first, second] = keysOf(creates);
    expect(second).not.toBe(first);
  });
}

test('without the right to file there is no control at all', async ({ page }) => {
  await openFailedResult(page, { grants: grant('write') });
  await expect(page.locator('app-manual-run-latest-result app-status-pill')).toContainText(
    'Failed',
  );
  await expect(
    page.locator(
      'app-manual-result-filing, app-filing-entry, [data-file-bug], [data-filing-no-connection]',
    ),
  ).toHaveCount(0);
});

for (const [name, connections] of [
  ['a read-only connection', 'jira-active'],
  ['no connection', 'empty'],
  ['a connection that must be authorised again', 'jira-needs-reauth,filing'],
] as const) {
  for (const locale of LOCALES) {
    test(`${name} gives the sentence and a way to Integrations (${locale})`, async ({ page }) => {
      await openFailedResult(page, { locale, connections });
      const sentence = page.locator('[data-filing-no-connection]');
      await expect(sentence).toContainText(
        locale === 'en'
          ? 'Filing a bug needs a Jira Cloud or Linear connection that is allowed to create issues.'
          : 'Để tạo lỗi, cần một kết nối Jira Cloud hoặc Linear đã được phép tạo issue.',
      );
      await expect(entry(page)).toHaveCount(0);
      await expect(sentence.getByRole('link')).toHaveAttribute('href', /\/trackers$/);
    });
  }
}

test('a failed connection read says so and can be retried after its wait', async ({ page }) => {
  await openFailedResult(page, { connections: 'unavailable' });
  const failed = page.locator('[data-filing-check-failed]');
  await expect(failed).toContainText('Could not check tracker connections.');
  const wait = failed.locator('app-retry-after');
  await expect(wait).toBeVisible();
  await expect(wait.getByRole('button')).toBeEnabled({ timeout: 5000 });
  await expect(entry(page)).toHaveCount(0);
});

test('Escape closes the preview and focus returns to the button', async ({ page }) => {
  await openDialog(page);
  await expect(dialog(page).locator('app-filing-preview')).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(dialog(page)).toHaveCount(0);
  await expect(entry(page)).toBeFocused();
});

async function storedText(page: Page): Promise<string> {
  return page.evaluate(async () => {
    const parts: string[] = [];
    for (const area of [localStorage, sessionStorage]) {
      for (let index = 0; index < area.length; index += 1) {
        const key = area.key(index) ?? '';
        parts.push(key, area.getItem(key) ?? '');
      }
    }
    for (const { name } of await indexedDB.databases()) {
      if (name === undefined) continue;
      const db = await new Promise<IDBDatabase>((resolve, reject) => {
        const request = indexedDB.open(name);
        request.onsuccess = () => resolve(request.result);
        request.onerror = () =>
          reject(new Error('IndexedDB read failed', { cause: request.error }));
      });
      for (const store of Array.from(db.objectStoreNames)) {
        const rows = await new Promise<unknown[]>((resolve, reject) => {
          const request = db.transaction(store).objectStore(store).getAll();
          request.onsuccess = () => resolve(request.result);
          request.onerror = () =>
            reject(new Error('IndexedDB read failed', { cause: request.error }));
        });
        parts.push(name, store, JSON.stringify(rows));
      }
      db.close();
    }
    parts.push(document.cookie, location.href);
    return parts.join('\n');
  });
}

test('after a filing nothing of the issue is stored or logged', async ({ page }) => {
  const messages: string[] = [];
  page.on('console', (message: ConsoleMessage) => messages.push(message.text()));
  page.on('pageerror', (error) => messages.push(error.message));

  await openPreview(page, { connections: CONNECTIONS.linear, create: 'linked' });
  const title = (await dialog(page).locator('[data-filing-title]').innerText()).trim();
  const link = (await dialog(page).locator('[data-filing-link]').innerText()).trim();
  const description = (await dialog(page).locator('[data-filing-description]').innerText())
    .split('\n')
    .map((line) => line.replace(/^#+\s*/, '').trim())
    .filter((line) => line.length > 20);
  await primary(page).click();
  const anchor = dialog(page).locator('[data-filing-issue-link]');
  await expect(anchor).toHaveAttribute('href', 'https://linear.app/evidgate/issue/WEB-301');
  await expect(anchor).toHaveAttribute('rel', 'noopener noreferrer');
  await expect(anchor).toHaveAttribute('target', '_blank');
  await dismiss(page).click();
  await expect(dialog(page)).toHaveCount(0);

  const forbidden = [
    title,
    link,
    ...description,
    'WEB-301',
    'linear.app',
    'evidgate.example',
    '018f0000-0000-7000-8b00-',
    '018f0000-0000-7000-8a00-',
    '018f0000-0000-7000-8000-0000000013f2',
  ];
  const stored = await storedText(page);
  const logged = messages.join('\n');
  for (const text of forbidden) {
    expect(stored, `stored: ${text}`).not.toContain(text);
    expect(logged, `console: ${text}`).not.toContain(text);
  }
});
