// Allowing and withdrawing issue creation on the Integrations card: the consent round trip and its
// outcomes, the one question before withdrawing, and the card showing the connection as it then is.
import { expect, test, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { fixtureLog, matching } from './manual-runs.support';
import { LOCALES, type ShellLocale } from './support';
import {
  card,
  incompletePath,
  TRACKER_READER,
  TRACKER_WRITER,
  trackersPath,
  variant,
} from './tracker.support';

const LIST = 'listTrackerConnections';
const MAY_FILE = variant(LIST, 'jira-may-file');
const READ_ONLY = variant(LIST, 'jira-active');

const WORDS: Readonly<
  Record<
    ShellLocale,
    {
      off: string;
      on: string;
      allow: string;
      withdraw: string;
      enabled: string;
      unchanged: string;
      done: string;
      title: string;
      confirm: string;
      cancel: string;
    }
  >
> = {
  en: {
    off: 'Evidgate does not create anything in Jira Cloud.',
    on: 'Allowed. Evidgate creates an issue only when a person files one',
    allow: 'Allow issue creation',
    withdraw: 'Withdraw issue creation',
    enabled: 'Jira Cloud: issue creation is allowed.',
    unchanged: 'Jira Cloud: nothing was changed.',
    done: 'Jira Cloud: issue creation withdrawn. Reconnect to read again.',
    title: 'Withdraw issue creation for Jira Cloud?',
    confirm: 'Withdraw',
    cancel: 'Cancel',
  },
  vi: {
    off: 'Evidgate không tạo gì trên Jira Cloud.',
    on: 'Đã cho phép. Evidgate chỉ tạo issue khi có người tạo lỗi',
    allow: 'Cho phép tạo issue',
    withdraw: 'Thu hồi quyền tạo issue',
    enabled: 'Jira Cloud: đã cho phép tạo issue.',
    unchanged: 'Jira Cloud: không có gì thay đổi.',
    done: 'Jira Cloud: đã thu hồi quyền tạo issue. Kết nối lại để đọc tiếp.',
    title: 'Thu hồi quyền tạo issue trên Jira Cloud?',
    confirm: 'Thu hồi',
    cancel: 'Hủy',
  },
};

const CONSENT_HOST = 'https://auth.atlassian.com/**';

/** The provider's consent screen is another site: answer it locally and keep the URL asked for. */
async function fakeConsentScreen(page: Page): Promise<string[]> {
  const asked: string[] = [];
  await page.route(CONSENT_HOST, async (route) => {
    asked.push(route.request().url());
    await route.fulfill({ contentType: 'text/html', body: '<h1>consent</h1>' });
  });
  return asked;
}

async function writes(page: Page, method: 'POST' | 'DELETE') {
  return matching(await fixtureLog(page), method, /\/write-consent$/);
}

const jira = (page: Page) => card(page, 'jira_cloud');
const state = (page: Page) => jira(page).locator('[data-tracker-write-state]');
const dialog = (page: Page) => page.locator('[data-tracker-dialog]');
const announcement = (page: Page) => page.locator('[data-tracker-write-announcement]');

for (const locale of LOCALES) {
  test(`allow leaves for the consent screen with the write scope, once (${locale})`, async ({
    page,
  }) => {
    const asked = await fakeConsentScreen(page);
    await page.goto(trackersPath(locale, [TRACKER_WRITER, READ_ONLY]));
    await expect(state(page)).toHaveText(WORDS[locale].off);
    await expect(jira(page).locator('[data-tracker-disclosure]')).toBeVisible();
    const allow = jira(page).locator('[data-tracker-allow]');
    await expect(allow).toHaveText(WORDS[locale].allow);
    await expect(allow).toHaveAttribute('aria-describedby', 'tracker-jira_cloud-write-disclosure');
    await allow.focus();
    await page.keyboard.press('Enter');
    await expect(page).toHaveURL(/^https:\/\/auth\.atlassian\.com\/authorize/);
    expect(asked).toHaveLength(1);
    expect(new URL(asked[0] ?? '').searchParams.get('scope')).toContain('write:jira-work');
  });

  test(`a successful return turns filing on (${locale})`, async ({ page }) => {
    await page.goto(
      trackersPath(locale, [TRACKER_WRITER, MAY_FILE, '?tracker=jira_cloud&consent=connected']),
    );
    const notice = page.locator('app-tracker-consent-notice [data-variant="write_enabled"]');
    await expect(notice).toContainText(WORDS[locale].enabled);
    await expect(state(page)).toContainText(WORDS[locale].on);
    await expect(jira(page).locator('[data-tracker-withdraw]')).toHaveText(WORDS[locale].withdraw);
    await expect.poll(() => new URL(page.url()).searchParams.get('consent')).toBeNull();
  });

  for (const [name, consent] of [
    ['declined', 'cancelled'],
    ['narrower than asked', 'failed'],
  ] as const) {
    test(`a ${name} return changes nothing (${locale})`, async ({ page }) => {
      await page.goto(
        trackersPath(locale, [TRACKER_WRITER, READ_ONLY, `?tracker=jira_cloud&consent=${consent}`]),
      );
      const notice = page.locator('app-tracker-consent-notice [data-variant="write_unchanged"]');
      await expect(notice).toContainText(WORDS[locale].unchanged);
      await expect(state(page)).toHaveText(WORDS[locale].off);
      await expect(jira(page).locator('[data-tracker-allow]')).toBeVisible();
    });
  }

  test(`an expired consent lands on the incomplete page (${locale})`, async ({ page }) => {
    await page.goto(incompletePath(locale));
    await expect(page.locator('h1')).toBeVisible();
    await expect(page.locator('app-tracker-consent-notice')).toHaveCount(0);
  });

  test(`withdraw asks once and the card then shows the connection as it is (${locale})`, async ({
    page,
  }) => {
    const words = WORDS[locale];
    await page.goto(trackersPath(locale, [TRACKER_WRITER, MAY_FILE, '?fixture.latency=500']));
    const opener = jira(page).locator('[data-tracker-withdraw]');
    await expect(opener).toHaveText(words.withdraw);
    await opener.focus();
    await page.keyboard.press('Enter');

    await expect(dialog(page)).toBeVisible();
    await expect(page.getByRole('alertdialog', { name: words.title })).toBeVisible();
    await expect(dialog(page).locator('[data-tracker-cancel]')).toBeFocused();
    await expectNoA11yViolations(page, `withdraw dialog ${locale}`);
    await page.keyboard.press('Escape');
    await expect(dialog(page)).toHaveCount(0);
    await expect(opener).toBeFocused();
    expect(await writes(page, 'DELETE')).toHaveLength(0);

    await page.keyboard.press('Enter');
    await expect(dialog(page).locator('[data-tracker-cancel]')).toBeFocused();
    await page.keyboard.press('Tab');
    const confirm = dialog(page).locator('[data-tracker-confirm]');
    await expect(confirm).toBeFocused();
    await page.keyboard.press('Enter');
    await page.keyboard.press('Enter');
    await expect(confirm).toHaveAttribute('aria-busy', 'true');
    await expect(dialog(page)).toHaveCount(0);
    await expect(announcement(page)).toContainText(words.done);
    await expect(jira(page).locator('[data-tracker-reauth]')).toBeVisible();
    await expect(jira(page).locator('[data-tracker-withdraw], [data-tracker-allow]')).toHaveCount(
      0,
    );
    await expect
      .poll(() => jira(page).evaluate((node) => node.contains(document.activeElement)))
      .toBe(true);
    const deletes = await writes(page, 'DELETE');
    expect(deletes).toHaveLength(1);
    expect(deletes[0]?.headers['idempotency-key']?.[0]).toEqual(expect.any(String));
  });

  test(`a reader sees the status and the disclosure and no control (${locale})`, async ({
    page,
  }) => {
    await page.goto(trackersPath(locale, [TRACKER_READER, MAY_FILE]));
    await expect(state(page)).toContainText(WORDS[locale].on);
    await expect(jira(page).locator('[data-tracker-disclosure]')).toBeVisible();
    await expect(jira(page).locator('[data-tracker-allow], [data-tracker-withdraw]')).toHaveCount(
      0,
    );
  });
}

const ALLOW_REFUSALS = [
  [
    'provider-unavailable',
    /Jira Cloud is not set up on this Evidgate installation\. Ask your administrator\./,
    /Jira Cloud chưa được thiết lập trên bản cài Evidgate này\. Hãy hỏi quản trị viên\./,
  ],
  [
    'forbidden',
    /You do not have permission to change issue creation for this project\./,
    /Bạn không có quyền thay đổi việc tạo issue của dự án này\./,
  ],
  [
    'reauth-required',
    /Reconnect Jira Cloud before allowing issue creation\./,
    /Hãy kết nối lại Jira Cloud trước khi cho phép tạo issue\./,
  ],
  [
    'unavailable',
    /Could not open Jira Cloud\. Try again\./,
    /Không thể mở Jira Cloud\. Hãy thử lại\./,
  ],
] as const;

for (const [name, en, vi] of ALLOW_REFUSALS) {
  for (const locale of LOCALES) {
    test(`a refused allow (${name}) says why and stays on the card (${locale})`, async ({
      page,
    }) => {
      await page.goto(
        trackersPath(locale, [TRACKER_WRITER, READ_ONLY, variant('authorizeTrackerWrite', name)]),
      );
      await jira(page).locator('[data-tracker-allow]').click();
      const expected = locale === 'en' ? en : vi;
      await expect(announcement(page)).toHaveText(expected);
      await expect(page).toHaveURL(/\/trackers/);
      expect(await writes(page, 'POST')).toHaveLength(1);
    });
  }
}

const WITHDRAW_REFUSALS = [
  [
    'forbidden',
    'You do not have permission to change issue creation for this project.',
    'Bạn không có quyền thay đổi việc tạo issue của dự án này.',
  ],
  [
    'unavailable',
    'Could not confirm the withdrawal. Try again.',
    'Chưa xác nhận được việc thu hồi. Hãy thử lại.',
  ],
] as const;

for (const [name, en, vi] of WITHDRAW_REFUSALS) {
  for (const locale of LOCALES) {
    test(`a refused withdraw (${name}) keeps the dialog with its reason (${locale})`, async ({
      page,
    }) => {
      await page.goto(
        trackersPath(locale, [TRACKER_WRITER, MAY_FILE, variant('withdrawTrackerWrite', name)]),
      );
      await jira(page).locator('[data-tracker-withdraw]').click();
      await dialog(page).locator('[data-tracker-confirm]').click();
      await expect(dialog(page).locator('[data-tracker-dialog-error]')).toContainText(
        locale === 'en' ? en : vi,
      );
      await expect(dialog(page)).toBeVisible();
    });
  }
}

test('a connection that is gone when withdrawing closes the question and says so', async ({
  page,
}) => {
  await page.goto(
    trackersPath('en', [TRACKER_WRITER, MAY_FILE, variant('withdrawTrackerWrite', 'not-found')]),
  );
  await jira(page).locator('[data-tracker-withdraw]').click();
  await dialog(page).locator('[data-tracker-confirm]').click();
  await expect(dialog(page)).toHaveCount(0);
  await expect(announcement(page)).toContainText(
    'The Jira Cloud connection changed. Check the card.',
  );
});
