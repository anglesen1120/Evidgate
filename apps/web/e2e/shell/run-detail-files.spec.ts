// The files of a run on the real fixture-backed page: what a caller with the right, without it and
// refused by the server sees and can do, on the evidence tab and in the attempt inspector.
import { expect, test, type BrowserContext, type Locator, type Page } from '@playwright/test';
import attemptsDocument from '../../../../fixtures/web-api/run-attempts/input.json';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { runDetailPath } from './run-detail.support';
import { LOCALES, withVariants, type ShellLocale } from './support';

/** The addresses the dev fixture answers with; no network serves them. */
const VIEW_URL = 'https://viewer.fixture.test/open';
const DOWNLOAD_URL = 'https://storage.fixture.test/run-file';

const WORDS = {
  en: {
    trace: /^Open trace/,
    report: /^Open report/,
    download: /^Download/,
    gated: 'needs the artifact:read_sensitive permission',
    unopenable: 'This file cannot be opened in the browser.',
    flagged: 'Withheld because the secret scan flagged this file.',
  },
  vi: {
    trace: /^Mở trace/,
    report: /^Mở báo cáo/,
    download: /^Tải xuống/,
    gated: 'cần quyền artifact:read_sensitive',
    unopenable: 'Không mở được tệp này trong trình duyệt.',
    flagged: 'Bị giữ lại vì bước quét bí mật đã gắn cờ tệp này.',
  },
} as const;

/** Answers both hosts and records what was asked of them. */
async function serveFiles(context: BrowserContext): Promise<string[]> {
  const asked: string[] = [];
  await context.route(/^https:\/\/(viewer|storage)\.fixture\.test\//, (route) => {
    asked.push(route.request().url());
    return route.fulfill({ contentType: 'text/html', body: '<!doctype html><title>file</title>' });
  });
  return asked;
}

async function openEvidence(page: Page, locale: ShellLocale, ...variants: string[]): Promise<void> {
  await page.goto(withVariants(runDetailPath({ locale, tab: 'evidence' }), variants));
  await expect(files(page).locator('[data-file-access]').first()).toBeVisible();
}

function files(page: Page): Locator {
  return page.locator('[data-run-files] app-run-files');
}

function row(page: Page, suffix: string): Locator {
  return page.locator(`app-run-files [data-row-id="018f0000-0000-7000-8000-00000000f1${suffix}"]`);
}

async function followed(context: BrowserContext, press: () => Promise<void>): Promise<Page> {
  const opened = context.waitForEvent('page');
  await press();
  return opened;
}

async function expectNoSidewaysScroll(page: Page): Promise<void> {
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
  expect(overflow).toBeLessThanOrEqual(0);
}

for (const locale of LOCALES) {
  const words = WORDS[locale];

  test(`a caller with the right opens and downloads each file (${locale})`, async ({
    page,
    context,
  }) => {
    const asked = await serveFiles(context);
    await openEvidence(page, locale);
    await expect(files(page).locator('[data-row-id]')).toHaveCount(4);
    await expect(row(page, '03').locator('[data-file-access] button')).toHaveCount(1);
    await expectNoA11yViolations(page, `run files ${locale}`);
    await expectNoSidewaysScroll(page);
    expect(asked).toEqual([]);

    for (const [suffix, name] of [
      ['01', words.trace],
      ['02', words.report],
    ] as const) {
      const tab = await followed(context, () =>
        row(page, suffix).getByRole('button', { name }).click(),
      );
      await tab.waitForURL(VIEW_URL);
      expect(await tab.evaluate(() => window.opener === null)).toBe(true);
      await tab.close();
    }
    const download = await followed(context, () =>
      row(page, '01').getByRole('button', { name: words.download }).click(),
    );
    await download.waitForURL(DOWNLOAD_URL);
    await download.close();
    expect(asked).toEqual([VIEW_URL, VIEW_URL, DOWNLOAD_URL]);
    expect(await page.content()).not.toContain('fixture.test');
  });

  test(`a caller without the right sees why both buttons are off (${locale})`, async ({
    page,
    context,
  }) => {
    const asked = await serveFiles(context);
    await openEvidence(page, locale, '?fixture.variant.listRunArtifacts=no-right');
    for (const [suffix, view] of [
      ['01', words.trace],
      ['02', words.report],
    ] as const) {
      for (const name of [view, words.download]) {
        const button = row(page, suffix).getByRole('button', { name });
        await expect(button).toBeDisabled();
        await expect(button).toHaveAccessibleDescription(new RegExp(words.gated));
      }
    }
    await expectNoA11yViolations(page, `gated run files ${locale}`);
    expect(asked).toEqual([]);
  });

  test(`a refused address is shown on its row and nothing is followed (${locale})`, async ({
    page,
    context,
  }) => {
    const asked = await serveFiles(context);
    await openEvidence(page, locale, '?fixture.variant.getArtifactDownloadUrl=forbidden');
    const target = row(page, '01');
    const tab = await followed(context, () =>
      target.getByRole('button', { name: words.trace }).click(),
    );
    await expect.poll(() => tab.isClosed()).toBe(true);
    await expect(target.locator('app-error-pattern')).toContainText('sensitivity_forbidden');

    await target.getByRole('button', { name: words.download }).click();
    await expect(target.locator('app-error-pattern')).toContainText('sensitivity_forbidden');
    await expect(target.getByRole('button', { name: words.download })).toBeEnabled();
    expect(context.pages()).toHaveLength(1);
    expect(asked).toEqual([]);
    await expectNoA11yViolations(page, `refused run file ${locale}`);
  });

  test(`a file with no viewer address closes the tab and stays downloadable (${locale})`, async ({
    page,
    context,
  }) => {
    const asked = await serveFiles(context);
    await openEvidence(page, locale, '?fixture.variant.getArtifactDownloadUrl=no-view');
    const target = row(page, '01');
    const tab = await followed(context, () =>
      target.getByRole('button', { name: words.trace }).click(),
    );
    await expect.poll(() => tab.isClosed()).toBe(true);
    await expect(target).toContainText(words.unopenable);
    await expect(target.getByRole('button', { name: words.download })).toBeEnabled();
    expect(asked).toEqual([]);
    await expectNoA11yViolations(page, `unopenable run file ${locale}`);
  });

  test(`a file that is not available offers no action (${locale})`, async ({ page }) => {
    await openEvidence(page, locale, '?fixture.variant.listRunArtifacts=unavailable');
    await expect(files(page).locator('[data-file-reason]')).toHaveCount(4);
    await expect(files(page).locator('[data-row-id] [data-file-access] button')).toHaveCount(0);
    await expect(row(page, '13')).toContainText(words.flagged);
    await expectNoA11yViolations(page, `unavailable run files ${locale}`);
  });

  test(`the attempt inspector lists that attempt's files only (${locale})`, async ({
    page,
    context,
  }) => {
    await serveFiles(context);
    await page.goto(runDetailPath({ locale, tab: 'attempts' }));
    const key = attemptsDocument.body.items[0]!.execution_key;
    await page
      .locator('app-attempts-table [data-row-id]')
      .filter({ hasText: key.slice(0, 6) })
      .first()
      .locator('button[appRowAction]')
      .click();
    const inspector = page.locator('app-attempt-inspector');
    const listed = inspector.locator('app-run-files');
    await expect(listed.locator('[data-row-id]')).toHaveCount(3);
    await expect(row(page, '02')).toHaveCount(0);
    await expectNoA11yViolations(page, `inspector files ${locale}`);

    const tab = await followed(context, () => listed.locator('[data-file-view]').first().click());
    await tab.waitForURL(VIEW_URL);
  });
}
