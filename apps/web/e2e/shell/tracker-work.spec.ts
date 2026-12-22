import { expect, test, type Locator, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { waitForDialogAnimations } from './support';
import { card, TRACKER_WRITER, trackersPath, variant } from './tracker.support';

const PATH = (queries: readonly (string | undefined)[]) =>
  trackersPath('en', [TRACKER_WRITER, ...queries]);

async function openImport(page: Page, cardLocator: Locator, option: RegExp): Promise<void> {
  await cardLocator.locator('[data-open-import]').click();
  const trigger = cardLocator.locator('hlm-select-trigger button');
  await expect(trigger).toBeVisible();
  await trigger.click();
  await page.getByRole('option', { name: option }).click();
  await expect(page.getByRole('option')).toHaveCount(0);
}

async function preview(page: Page, cardLocator: Locator): Promise<void> {
  await cardLocator.locator('[data-preview]').click();
  await expect(cardLocator.locator('app-tracker-import-preview app-data-table')).toBeVisible();
}

function resultCount(cardLocator: Locator, id: string): Locator {
  return cardLocator.locator(`app-tracker-import-result [data-count="${id}"] dd`);
}

test('a writer picks a Jira site, previews, pages through and imports counts', async ({ page }) => {
  await page.goto(PATH([]));
  const jira = card(page, 'jira_cloud');
  await expect(jira.locator('[data-tracker-state]')).toContainText('Connected');
  await expect(jira.locator('[data-sync-line]')).toContainText('Up to date');
  await expect(jira.locator('app-tracker-sync-status')).toContainText('Last full sync');

  await openImport(page, jira, /Minh Châu/);
  await expect(jira.locator('label[for$="-resource_id"]')).toContainText('Site');
  await preview(page, jira);

  const rows = jira.locator('app-tracker-import-preview [data-row-id]');
  await expect(rows).toHaveCount(4);
  await expect(jira.locator('app-tracker-import-preview [data-row-id="PAY-101"]')).toBeVisible();
  await expect(jira.locator('app-tracker-import-preview [data-excerpt]').first()).toBeVisible();
  await expect(jira.locator('app-tracker-import-preview [data-more-note]')).toContainText(
    'Import reads all matches, not only those shown.',
  );
  await expectNoA11yViolations(page, 'Jira preview');

  await jira.locator('[data-show-more]').click();
  await expect(rows).toHaveCount(8);
  await expect(jira.locator('[data-show-more]')).toHaveCount(0);

  await jira.locator('[data-import]').click();
  const result = jira.locator('app-tracker-import-result');
  await expect(result.locator('[data-verdict]')).toContainText('Import finished');
  await expect(resultCount(jira, 'read')).toHaveText('8');
  await expect(resultCount(jira, 'created')).toHaveText('5');
  await expect(resultCount(jira, 'tracker_items')).toHaveText('3');
  await expect(result.locator('h4')).toBeFocused();
  await expectNoA11yViolations(page, 'Jira import result');
});

test('a Linear import picks a team and shows the Linear fields', async ({ page }) => {
  await page.goto(PATH([variant('listTrackerConnections', 'linear-active')]));
  const linear = card(page, 'linear');
  await expect(linear.locator('[data-tracker-state]')).toContainText('Connected');

  await linear.locator('[data-open-import]').click();
  const trigger = linear.locator('hlm-select-trigger button');
  await expect(trigger).toBeVisible();
  await expect(linear.locator('label[for$="-resource_id"]')).toContainText('Team');
  await expect(linear.locator('[data-field="project_ref"]')).toBeVisible();
  await expect(linear.locator('[data-field="cycle_ref"]')).toBeVisible();
  await expect(linear.locator('[data-field="bug_label"]')).toBeVisible();
  await expect(linear.locator('[data-field="project_ref"]')).toHaveCount(1);
  await expect(linear.locator('[data-field="epic_ref"]')).toHaveCount(0);

  await trigger.click();
  await page.getByRole('option', { name: /Nền tảng/ }).click();
  await preview(page, linear);
  await expect(linear.locator('app-tracker-import-preview [data-row-id]')).toHaveCount(4);
  await expectNoA11yViolations(page, 'Linear preview');
});

test('an import that stops early can continue from its cursor', async ({ page }) => {
  await page.goto(PATH([variant('importTrackerIssues', 'item-cap')]));
  const jira = card(page, 'jira_cloud');
  await openImport(page, jira, /Minh Châu/);
  await preview(page, jira);
  await jira.locator('[data-import]').click();

  const result = jira.locator('app-tracker-import-result');
  await expect(result.locator('[data-verdict]')).toContainText(
    'Import stopped early. Not everything was imported.',
  );
  await expect(result.locator('[data-verdict]')).toContainText('It reached the limit for one run.');
  await expect(resultCount(jira, 'read')).toHaveText('4');
  await expect(resultCount(jira, 'created')).toHaveText('3');
  await expect(resultCount(jira, 'tracker_items')).toHaveText('1');
  await expect(result.locator('[data-continue]')).toBeVisible();
  await expectNoA11yViolations(page, 'stopped import');

  await result.locator('[data-continue]').click();
  await expect(result.locator('[data-verdict]')).toContainText('Import finished');
  await expect(resultCount(jira, 'read')).toHaveText('8');
  await expect(resultCount(jira, 'created')).toHaveText('5');
  await expect(resultCount(jira, 'tracker_items')).toHaveText('3');
  await expect(result.locator('[data-continue]')).toHaveCount(0);
  await expectNoA11yViolations(page, 'continued import');
});

test('Sync now shows queued, running, then the completed run', async ({ page }) => {
  await page.goto(PATH([]));
  const jira = card(page, 'jira_cloud');
  const line = jira.locator('[data-sync-line]');
  await expect(line).toContainText('Up to date');
  await expect(jira.locator('[data-sync-now]')).toBeVisible();

  await jira.locator('[data-sync-now]').click();
  await expect(line).toContainText('Queued', { timeout: 5_000 });
  await expect(line).toContainText('Sync is waiting to start.');
  await expect(jira.locator('[data-sync-now]')).toHaveText('Sync in progress');
  await expect(jira.locator('[data-sync-now]')).toHaveAttribute('aria-disabled', 'true');

  await expect(line).toContainText('Syncing', { timeout: 15_000 });
  await expect(line).toContainText('Reading from Jira Cloud.');
  await expect(line).toContainText('Up to date', { timeout: 15_000 });
  await expect(line).toContainText('The last sync finished.');
  await expect(jira.locator('[data-sync-now]')).toHaveText('Sync now');
  await expect(jira.locator('[data-sync-counts] [data-count="created"] dd')).toHaveText('5');
  await expectNoA11yViolations(page, 'Sync now completed');
});

test('Sync now shows a partial run with its reason', async ({ page }) => {
  await page.goto(PATH([variant('getTrackerSyncStatus', 'deadline')]));
  const jira = card(page, 'jira_cloud');
  const line = jira.locator('[data-sync-line]');
  await expect(line).toContainText('Partly synced');
  await expect(line).toContainText(
    'The run ran out of time. What was not read was left unchanged.',
  );

  await jira.locator('[data-sync-now]').click();
  await expect(line).toContainText('Queued', { timeout: 5_000 });
  await expect(line).toContainText('Syncing', { timeout: 15_000 });
  await expect(line).toContainText('Partly synced', { timeout: 15_000 });
  await expect(line).toContainText(
    'The run ran out of time. What was not read was left unchanged.',
  );
  await expectNoA11yViolations(page, 'Sync now partial');
});

test('Sync now shows a failed run with its reason', async ({ page }) => {
  await page.goto(PATH([variant('getTrackerSyncStatus', 'failed')]));
  const jira = card(page, 'jira_cloud');
  const line = jira.locator('[data-sync-line]');
  await expect(line).toContainText('Sync failed');
  await expect(line).toContainText('Jira Cloud could not be reached.');

  await jira.locator('[data-sync-now]').click();
  await expect(line).toContainText('Queued', { timeout: 5_000 });
  await expect(line).toContainText('Syncing', { timeout: 15_000 });
  await expect(line).toContainText('Sync failed', { timeout: 15_000 });
  await expect(line).toContainText('Jira Cloud could not be reached.');
  await expectNoA11yViolations(page, 'Sync now failed');
});

test('disconnect dialog keeps focus on Cancel, closes on Escape and confirms by keyboard', async ({
  page,
}) => {
  await page.goto(PATH([]));
  const jira = card(page, 'jira_cloud');
  await expect(jira.locator('[data-tracker-state]')).toContainText('Connected');

  const opener = jira.locator('[data-tracker-disconnect]');
  await opener.click();
  const dialog = page.locator('[data-tracker-dialog]');
  await expect(dialog).toBeVisible();
  await waitForDialogAnimations(page, '[data-tracker-dialog]');
  const cancel = dialog.locator('[data-tracker-cancel]');
  await expect(cancel).toBeFocused();
  await expect(dialog).toContainText('Disconnect Jira Cloud?');
  await expectNoA11yViolations(page, 'disconnect dialog');

  await page.keyboard.press('Escape');
  await expect(dialog).toHaveCount(0);
  await expect(opener).toBeFocused();

  await opener.click();
  await expect(dialog).toBeVisible();
  await waitForDialogAnimations(page, '[data-tracker-dialog]');
  await expect(cancel).toBeFocused();
  await page.keyboard.press('Tab');
  const confirm = dialog.locator('[data-tracker-confirm]');
  await expect(confirm).toBeFocused();
  await page.keyboard.press('Enter');

  await expect(dialog).toHaveCount(0);
  await expect(jira).toBeFocused();
  await expect(jira.locator('[data-tracker-state]')).toContainText('Disconnected');
  await expect(jira.locator('[data-tracker-disconnect]')).toHaveCount(0);
  await expect(jira.locator('[data-tracker-connect]')).toContainText('Connect Jira Cloud again');
  await expectNoA11yViolations(page, 'after disconnect');
});

test('Connect reports a provider that is not set up', async ({ page }) => {
  await page.goto(
    PATH([
      variant('listTrackerConnections', 'empty'),
      variant('authorizeTrackerConnection', 'provider-unavailable'),
    ]),
  );
  const linear = card(page, 'linear');
  await linear.locator('[data-tracker-connect]').click();
  await expect(linear.locator('[data-tracker-failure="provider_unavailable"]')).toContainText(
    'Linear is not set up on this Evidgate installation. Ask your administrator.',
  );
  await expect(linear.locator('[data-tracker-connect]')).toBeVisible();
  await expectNoA11yViolations(page, 'connect failure');
});
