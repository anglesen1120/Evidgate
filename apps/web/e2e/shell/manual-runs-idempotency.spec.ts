// One result per press: a double press sends once, a lost answer retries with the same
// Idempotency-Key, and a refusal is never shown or announced as saved.
import { expect, test } from '@playwright/test';
import {
  expectAnnounced,
  fixtureLog,
  grant,
  liveStatus,
  matching,
  openRun,
  pressKey,
  RUN,
  variant,
  WORDS,
} from './manual-runs.support';

test('a double press sends one result with one Idempotency-Key', async ({ page }) => {
  await openRun(page, 'en', RUN.open, [grant('write'), variant('recordManualResult', 'slow')]);
  await pressKey(page, 'p');
  await pressKey(page, 'p');
  await expectAnnounced(page, /Saved: Passed\. \d+ not executed\./);
  await expect(page.locator('app-manual-run-latest-result app-status-pill')).toContainText(
    'Passed',
  );

  const calls = matching(await fixtureLog(page), 'POST', /\/results$/);
  expect(calls).toHaveLength(1);
  expect(calls[0]?.headers['idempotency-key']?.[0]).toEqual(expect.any(String));
});

test('a lost answer retried with the same key gives one result', async ({ page }) => {
  const words = WORDS.en;
  await openRun(page, 'en', RUN.open, [grant('write'), variant('recordManualResult', 'lost-once')]);
  await pressKey(page, 'f');
  await expectAnnounced(page, words.resultUnknown);
  await expect(page.locator('[data-retry-result]')).toBeVisible();

  const retry = page.locator('[data-retry-result]');
  await expect(retry).toBeFocused();
  await page.keyboard.press('Enter');
  await expectAnnounced(page, /Saved: Failed\. \d+ not executed\./);
  await expect(page.locator('app-manual-run-latest-result app-status-pill')).toContainText(
    'Failed',
  );

  const calls = matching(await fixtureLog(page), 'POST', /\/results$/);
  expect(calls).toHaveLength(2);
  const keys = calls.map((call) => call.headers['idempotency-key']?.[0] ?? null);
  expect(keys[0]).not.toBeNull();
  expect(keys[1]).toBe(keys[0]);
});

test('a refused result is never shown or announced as saved', async ({ page }) => {
  const words = WORDS.en;
  await openRun(
    page,
    'en',
    RUN.open,
    [grant('write'), variant('recordManualResult', 'refused')],
    2,
  );
  await pressKey(page, 'p');

  await expectAnnounced(page, words.resultRefused);
  await expect(page.locator('[data-result-buttons]')).toBeVisible();
  await expect(page.locator('app-manual-run-latest-result app-status-pill')).toContainText(
    'Failed',
  );
  await expect(page.locator('app-manual-run-latest-result app-status-pill')).not.toContainText(
    'Passed',
  );
  expect(await liveStatus(page)).not.toContain('Saved');
  const calls = matching(await fixtureLog(page), 'POST', /\/results$/);
  expect(calls).toHaveLength(1);
});
