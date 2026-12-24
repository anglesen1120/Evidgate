// Constants and drivers shared by the manual-run state specs.
import { expect, type BrowserContext, type Page } from '@playwright/test';
import { fixtureLog, matching, pngFile } from './manual-runs.support';
import type { ShellLocale } from './support';

export const RESULTS = /\/manual-runs\/[^/]+\/results$/;
export const UPLOAD_URLS = /\/files\/upload-url$/;
export const LOCALES = ['en', 'vi'] as const satisfies readonly ShellLocale[];
export const WRITE_CONTROLS = [
  '[data-result-buttons]',
  '[data-add-files]',
  '[data-file-input]',
  '#manual-run-note',
  '[data-close-run]',
  '[data-change-release]',
  '[data-keys]',
  'app-manual-run-shortcut-help',
];

export async function resultPosts(page: Page): Promise<number> {
  return matching(await fixtureLog(page), 'POST', RESULTS).length;
}

export async function expectNoWriteControl(page: Page): Promise<void> {
  for (const selector of WRITE_CONTROLS) {
    await expect(page.locator(selector), `${selector} must not be in the DOM`).toHaveCount(0);
  }
}

export async function chooseFiles(page: Page, names: readonly string[]): Promise<void> {
  await page.locator('[data-file-input]').setInputFiles(names.map((name) => pngFile(name)));
}

export function fileRow(page: Page, name: string) {
  return page
    .locator('[data-file]')
    .filter({ has: page.locator('[data-file-name]', { hasText: name }) });
}

export async function allowDownloads(context: BrowserContext): Promise<void> {
  await context.route('https://fixture-download.invalid/**', (route) =>
    route.fulfill({
      status: 200,
      headers: { 'Content-Type': 'text/html' },
      body: '<p>fixture download</p>',
    }),
  );
}
