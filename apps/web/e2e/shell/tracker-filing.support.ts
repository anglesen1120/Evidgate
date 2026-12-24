// Shared addresses, locators and request-log helpers of the "file a bug" browser specs.
import { expect, type Locator, type Page } from '@playwright/test';
import { fixtureLog, openRun, RUN, variant, type FixtureCall } from './manual-runs.support';
import type { ShellLocale } from './support';

/** A session that records manual results and may file bugs. */
export const FILER_GRANTS = 'fixture.variant.listPermissions=manual-run-file';

/** The open run's case 2 holds the failed latest result. */
export const FAILED_POSITION = 2;

export const CONNECTIONS = {
  jira: 'jira-may-file',
  linear: 'jira-none,linear-active,linear-may-file',
  both: 'jira-active,linear-active,filing',
} as const;

export interface FilingPageOptions {
  readonly locale?: ShellLocale;
  readonly connections?: string;
  readonly preview?: string;
  readonly create?: string;
  readonly grants?: string;
  readonly extra?: readonly string[];
}

export async function openFailedResult(page: Page, options: FilingPageOptions = {}): Promise<void> {
  const queries = [
    options.grants ?? FILER_GRANTS,
    variant('listTrackerConnections', options.connections ?? CONNECTIONS.jira),
    ...(options.preview ? [variant('previewTrackerIssue', options.preview)] : []),
    ...(options.create ? [variant('createTrackerIssue', options.create)] : []),
    ...(options.extra ?? []),
  ];
  await openRun(page, options.locale ?? 'en', RUN.open, queries, FAILED_POSITION);
  await expect(page.locator('app-manual-run-latest-result app-status-pill')).toBeVisible();
}

export function entry(page: Page): Locator {
  return page.locator('[data-file-bug]');
}

export function dialog(page: Page): Locator {
  return page.locator('[data-filing-dialog]');
}

export function primary(page: Page): Locator {
  return page.locator('[data-filing-primary]');
}

export function dismiss(page: Page): Locator {
  return page.locator('[data-filing-close]');
}

/** The dialog's own live region: every step is spoken from here. */
export function announcer(page: Page): Locator {
  return dialog(page).locator('app-live-status [role="status"]');
}

export async function openDialog(page: Page, options: FilingPageOptions = {}): Promise<void> {
  await openFailedResult(page, options);
  await entry(page).click();
  await expect(dialog(page)).toBeVisible();
}

/** Opens the dialog and waits until the server's preview is on screen. */
export async function openPreview(page: Page, options: FilingPageOptions = {}): Promise<void> {
  await openDialog(page, options);
  await expect(dialog(page).locator('app-filing-preview')).toBeVisible();
}

function pathOf(call: FixtureCall): string {
  return new URL(call.url, 'http://fixtures.invalid').pathname;
}

export interface FilingCalls {
  readonly previews: readonly FixtureCall[];
  readonly creates: readonly FixtureCall[];
  readonly reads: readonly FixtureCall[];
}

export async function filingCalls(page: Page): Promise<FilingCalls> {
  const log = await fixtureLog(page);
  const posts = log.filter((call) => call.method === 'POST');
  return {
    previews: posts.filter((call) => pathOf(call).endsWith('/tracker/issues/preview')),
    creates: posts.filter((call) => pathOf(call).endsWith('/tracker/issues')),
    reads: log.filter(
      (call) => call.method === 'GET' && /\/tracker\/issues\/[^/]+$/.test(pathOf(call)),
    ),
  };
}

export function keysOf(calls: readonly FixtureCall[]): (string | null)[] {
  return calls.map((call) => call.headers['idempotency-key']?.[0] ?? null);
}

export async function createCount(page: Page): Promise<number> {
  return (await filingCalls(page)).creates.length;
}

/** Presses Tab until `target` holds focus, so a test reaches a control the way a keyboard user does. */
export async function tabTo(page: Page, target: Locator, limit = 60): Promise<void> {
  for (let step = 0; step < limit; step += 1) {
    if (await target.evaluate((node) => node === document.activeElement).catch(() => false)) return;
    await page.keyboard.press('Tab');
  }
  await expect(target, 'reachable with Tab').toBeFocused();
}
