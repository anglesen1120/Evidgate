import { expect, test, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import type {} from '../../src/app/core/dev-fixtures/fixture-request-log';
import {
  expectFieldColumns,
  LOCALES,
  THEMES,
  ORG_ACME,
  PROJECT_STOREFRONT,
  localePath,
  withVariants,
  seedStoredTheme,
  waitForDialogAnimations,
  type ShellLocale,
} from './support';

function path(locale: ShellLocale, variant = 'ok', writable = true, read = 'ok') {
  return withVariants(
    localePath(locale, '/orgs/' + ORG_ACME + '/projects/' + PROJECT_STOREFRONT + '/ai-settings'),
    [
      '?fixture.variant.listPermissions=ai-settings-' + (writable ? 'write' : 'read'),
      '?fixture.variant.saveProjectAiSettings=' + variant,
      '?fixture.variant.getProjectAiSettings=' + read,
    ],
  );
}
function consentPath(locale: ShellLocale, rows: 'ok' | 'active') {
  return withVariants(
    localePath(locale, '/orgs/' + ORG_ACME + '/projects/' + PROJECT_STOREFRONT + '/ai-settings'),
    [
      '?fixture.variant.listPermissions=ai-settings-consent',
      '?fixture.variant.listHealingOptIns=' + rows,
    ],
  );
}
/** The consent reads and writes so far, as `METHOD last-segment`, in the order they were sent. */
function consentCalls(page: Page): Promise<string[]> {
  return page.evaluate(() =>
    (window.__evidgateFixtureRequests ?? [])
      .filter((request) => request.url.includes('/healing/optin-requests'))
      .map((request) => {
        const segments = new URL(request.url, 'http://127.0.0.1').pathname.split('/');
        return request.method + ' ' + segments.at(-1);
      }),
  );
}
const CONSENT_COPY = {
  en: { off: 'AI is off', on: 'AI is on', sole: 'By one member alone', you: 'You' },
  vi: { off: 'AI đang tắt', on: 'AI đang bật', sole: 'Do một thành viên tự duyệt', you: 'Bạn' },
} as const;
for (const locale of LOCALES) {
  test.describe('AI settings ' + locale, () => {
    test('loads, edits, saves with loaded ETag and inspects the immutable saved version', async ({
      page,
    }) => {
      await page.goto(path(locale));
      await expect(page.locator('#ai-writing_style')).toHaveValue(
        'Use concise observable steps for the fixture checkout.',
      );
      const guidance = page.locator('#ai-writing_style');
      expect(
        await guidance.evaluate((element) => {
          const style = getComputedStyle(element);
          return element.getBoundingClientRect().height >= 3 * parseFloat(style.lineHeight);
        }),
      ).toBe(true);
      await page
        .locator('#ai-writing_style')
        .fill('Concise updated review-only checkout guidance.');
      const reason = 'Long reason '.repeat(50).slice(0, 500);
      await page.locator('#ai-reason').fill(reason);
      await page.locator('[data-ai-save]').focus();
      await page.keyboard.press('Enter');
      await expect(page.locator('[data-ai-saved]')).toBeVisible();
      const puts = await page.evaluate((projectId) => {
        return (window.__evidgateFixtureRequests ?? []).filter(
          (request) =>
            request.method === 'PUT' &&
            new URL(request.url, 'http://127.0.0.1').pathname ===
              '/v1/projects/' + projectId + '/ai-settings',
        );
      }, PROJECT_STOREFRONT);
      expect(puts).toHaveLength(1);
      expect(puts[0]?.headers['if-match']).toEqual(['"2"']);
      expect(puts[0]?.headers['idempotency-key']?.[0]).toBeTruthy();
      await page.locator('[data-ai-history-tab]').click();
      await page.locator('[data-ai-inspect]').first().click();
      await expect(page.locator('[data-ai-version-detail]')).toContainText(
        'Concise updated review-only checkout guidance.',
      );
      const snapshot = page.locator('[data-ai-version-detail] dl');
      for (const width of [1440, 390]) {
        await page.setViewportSize({ width, height: 800 });
        await expectFieldColumns(snapshot, width === 390 ? 1 : 2);
        await expect(snapshot.locator('div').first()).toHaveCSS('grid-column', '1 / -1');
      }
      await page.setViewportSize({ width: 320, height: 800 });
      await page.locator('[data-ai-version-view]').first().click();
      await waitForDialogAnimations(page, '[role="dialog"]');
      const dialog = page.getByRole('dialog');
      await expect(dialog.locator('[hlmDialogSubject]')).toContainText('3');
      await expect(dialog.locator('[hlmDialogSubject]')).not.toContainText(reason);
      const summary = dialog.locator('dl').first();
      const provenance = dialog.locator('dl').nth(1);
      await expect(summary).toContainText(reason);
      for (const width of [1440, 900, 320]) {
        await page.setViewportSize({ width, height: 800 });
        const columns = width === 320 ? 1 : 2;
        await expectFieldColumns(summary, columns);
        await expect(provenance).toHaveCSS(
          'grid-template-columns',
          columns === 1 ? /^[\d.]+px$/ : /^[\d.]+px [\d.]+px$/,
        );
        const identifiers = provenance.locator(':scope > div:has(app-copyable-identifier)');
        await expect(identifiers).toHaveCount(3);
        const widths = await identifiers.evaluateAll((fields) =>
          fields.map((field) => ({
            field: field.getBoundingClientRect().width,
            grid: field.parentElement?.getBoundingClientRect().width ?? 0,
          })),
        );
        for (const { field, grid } of widths) {
          expect(Math.abs(field - grid)).toBeLessThanOrEqual(1);
        }
        for (const field of [
          summary.locator(':scope > div').filter({ hasText: reason }),
          dialog.locator('app-ai-settings-snapshot-fields dl > div').first(),
        ]) {
          expect(
            await field.evaluate((el) => el.clientWidth === el.parentElement?.clientWidth),
          ).toBe(true);
        }
      }
      const content = dialog.locator('hlm-dialog-content');
      const header = dialog.locator('header');
      const contentBounds = await content.boundingBox();
      const headerBounds = await header.boundingBox();
      expect(headerBounds).not.toBeNull();
      expect(contentBounds).not.toBeNull();
      expect(headerBounds?.height).toBeLessThan((contentBounds?.height ?? 0) / 2);
      await content.evaluate((element) => element.scrollTo(0, element.scrollHeight));
      await expect(dialog.locator('footer button')).toBeInViewport();
    });
    test('412 fetches server snapshot and keeps the unsaved draft after Escape', async ({
      page,
    }) => {
      await page.goto(path(locale, 'conflict'));
      await page.locator('#ai-writing_style').fill('Unsaved conflict fixture guidance.');
      await page.locator('[data-ai-save]').click();
      const dialog = page.getByRole('dialog');
      await expect(dialog).toBeVisible();
      await expect(dialog).toContainText('The other fixture editor saved this guidance.');
      await page.keyboard.press('Escape');
      await expect(dialog).not.toBeVisible();
      await expect(page.locator('#ai-writing_style')).toHaveValue(
        'Unsaved conflict fixture guidance.',
      );
    });
    test('422 errors stay associated with retained input', async ({ page }) => {
      await page.goto(path(locale, 'validation'));
      await page.locator('#ai-writing_style').fill('Retained refused fixture guidance.');
      await page.locator('[data-ai-save]').click();
      await expect(page.locator('#ai-errors')).toBeVisible();
      await expect(page.locator('#ai-writing_style')).toHaveAttribute('aria-invalid', 'true');
      await expect(page.locator('#ai-writing_style')).toHaveValue(
        'Retained refused fixture guidance.',
      );
    });
    test('history pages and two independently fetched versions can be compared', async ({
      page,
    }) => {
      await page.goto(path(locale));
      await page.locator('[data-ai-history-tab]').click();
      await page.locator('[data-ai-inspect]').first().click();
      await expect(page.locator('[data-ai-version-detail]')).toBeVisible();
      await page
        .getByRole('button', {
          name: locale === 'vi' ? 'Trang sau' : 'Next page',
          exact: true,
        })
        .click();
      await page
        .getByRole('button', {
          name: locale === 'vi' ? 'So sánh với 1' : 'Compare with 1',
          exact: true,
        })
        .click();
      await expect(page.locator('[data-ai-diff]')).toContainText(
        'Write fixture checkout steps in the active voice.',
      );
    });
    test('readable without write has an explained disabled Save', async ({ page }) => {
      await page.goto(path(locale, 'ok', false));
      await expect(page.locator('[data-ai-save]')).toBeDisabled();
      await expect(page.locator('#ai-write-reason')).toContainText('project:write');
    });
    test('403 does not expose the readable settings form', async ({ page }) => {
      await page.goto(path(locale, 'ok', true, 'forbidden'));
      await expect(page.locator('app-forbidden-pattern')).toBeVisible();
      await expect(page.locator('#ai-writing_style')).toHaveCount(0);
    });
    test('visible output-language labels toggle uniquely named checkboxes', async ({ page }) => {
      await page.goto(path(locale));
      const names =
        locale === 'vi'
          ? { en: 'Tiếng Anh', vi: 'Tiếng Việt' }
          : { en: 'English', vi: 'Vietnamese' };
      for (const language of ['en', 'vi'] as const) {
        const checkbox = page.getByRole('checkbox', { name: names[language], exact: true });
        await expect(checkbox).toHaveCount(1);
        const checked = await checkbox.isChecked();
        await page.locator('#ai-language-label-' + language).click();
        if (checked) await expect(checkbox).not.toBeChecked();
        else await expect(checkbox).toBeChecked();
        await page.locator('#ai-language-label-' + language).click();
        if (checked) await expect(checkbox).toBeChecked();
        else await expect(checkbox).not.toBeChecked();
      }
    });
    test('Save and Retry respect Retry-After without automatic resubmission', async ({ page }) => {
      await page.clock.install({ time: new Date('2026-11-19T00:00:00Z') });
      await page.goto(path(locale, 'unavailable'));
      await expect(page.locator('#ai-writing_style')).toBeVisible();
      await page.clock.pauseAt(new Date('2026-11-19T01:00:00Z'));
      await page.locator('[data-ai-save]').click();
      await page.clock.runFor(50);
      const retry = page.locator('app-retry-after button');
      await expect(page.locator('[data-ai-save]')).toBeDisabled();
      await expect(retry).toBeDisabled();
      await page.locator('#ai-writing_style').fill('Draft edited during the wait.');
      await page.clock.runFor(50);
      await expect(page.locator('[data-ai-save]')).toBeDisabled();
      await expect(retry).toBeDisabled();
      await page.clock.runFor(1000);
      await expect(page.locator('[data-ai-save]')).toBeEnabled();
      await expect(retry).toBeEnabled();
      expect(
        await page.evaluate(
          () =>
            (window.__evidgateFixtureRequests ?? []).filter((request) => request.method === 'PUT')
              .length,
        ),
      ).toBe(1);
    });
    test('the header description owns the row at 390', async ({ page }) => {
      await page.setViewportSize({ width: 390, height: 844 });
      await page.goto(path(locale));
      const description = page.locator('main app-page-header p.header-description');
      await expect(description).toBeVisible();
      expect((await description.boundingBox())!.width).toBeGreaterThan(260);
    });

    test('no sideways document scroll with long values at every width', async ({ page }) => {
      await page.goto(path(locale));
      const long = 'https://staging.storefront.fixture.test/' + 'checkout-validation-'.repeat(12);
      await page.locator('#ai-environment_url').fill(long);
      await page.locator('#ai-critical').fill('Unbrokencheckoutcriterion'.repeat(10));
      for (const width of [1440, 900, 768, 390]) {
        await page.setViewportSize({ width, height: 900 });
        for (const tab of ['[role="tab"]:first-child', '[data-ai-history-tab]']) {
          await page.locator(tab).click();
          await expect
            .poll(() => page.evaluate(() => document.documentElement.scrollWidth - innerWidth), {
              message: tab + ' at ' + width,
            })
            .toBeLessThanOrEqual(0);
        }
      }
    });
    test('the only member turns AI on, leaves the page, and finds it still on', async ({
      page,
    }) => {
      const copy = CONSENT_COPY[locale];
      await page.goto(consentPath(locale, 'ok'));
      const status = page.locator('#ai-consent-status');
      const turnOn = page.locator('[data-ai-consent-turn-on]');
      await expect(status).toHaveText(copy.off);
      await expect(turnOn).toBeDisabled();
      await page.locator('#ai-consent-test-data').click();
      await expect(turnOn).toBeDisabled();
      await page.locator('#ai-consent-sole').click();
      await turnOn.click();
      await expect(status).toHaveText(copy.on);
      await expect(page.locator('[data-ai-consent-mode]')).toHaveText(copy.sole);
      await expect(page.locator('[data-ai-consent-who]')).toHaveText(copy.you);
      const writes = (await consentCalls(page)).filter((call) => call.startsWith('POST'));
      expect(writes).toEqual(['POST optin-requests', 'POST approve']);
      await expectNoA11yViolations(page, 'AI consent on ' + locale);

      // In-app navigation keeps the fixture session, so coming back reads the stored row again.
      const before = (await consentCalls(page)).length;
      await page.locator('app-shell-nav nav a[href$="/overview"]').last().click();
      await expect(page.locator('app-ai-consent-card')).toHaveCount(0);
      await page.goBack();
      await expect(status).toHaveText(copy.on);
      await expect(page.locator('[data-ai-consent-mode]')).toHaveText(copy.sole);
      expect((await consentCalls(page)).slice(before)).toEqual(['GET optin-requests']);
    });

    test('an active consent reads as on, and again after a reload', async ({ page }) => {
      const copy = CONSENT_COPY[locale];
      await page.goto(consentPath(locale, 'active'));
      for (const visit of ['first read', 'reload']) {
        if (visit === 'reload') await page.reload();
        await expect(page.locator('#ai-consent-status'), visit).toHaveText(copy.on);
        await expect(page.locator('[data-ai-consent-mode]'), visit).toHaveText(copy.sole);
        await expect(page.locator('[data-ai-consent-withdraw]'), visit).toBeVisible();
        await expect(page.locator('[data-ai-consent-turn-on]')).toHaveCount(0);
      }
    });

    test('every state is carried by an icon and words, not by colour', async ({ page }) => {
      await page.goto(path(locale));
      const consent = page.locator('#ai-consent-status');
      await expect(consent.locator('hlm-icon svg')).toBeVisible();
      // The write session holds no healing grant, so the card may only say who can see consent.
      await expect(consent).toHaveText(locale === 'vi' ? 'Chỉ quản trị viên' : 'Admins only');
      await page.locator('#ai-writing_style').fill('Changed review-only guidance.');
      const dirty = page.locator('[data-ai-dirty]');
      await expect(dirty.locator('hlm-icon svg')).toBeVisible();
      await expect(dirty).not.toHaveText('');
      await page.locator('[data-ai-save]').click();
      const saved = page.locator('[data-ai-saved]');
      await expect(saved.locator('hlm-icon svg')).toBeVisible();
      await expect(saved).not.toHaveText('');
    });
    test('a refused save is stated with an icon and words beside Save', async ({ page }) => {
      await page.goto(path(locale, 'validation'));
      await page.locator('#ai-writing_style').fill('Refused review-only guidance.');
      await page.locator('[data-ai-save]').click();
      const failed = page.locator('[data-ai-save-error]');
      await expect(failed.locator('hlm-icon svg')).toBeVisible();
      await expect(failed).not.toHaveText('');
    });
    test('template and version dialogs return focus to what opened them', async ({ page }) => {
      await page.goto(path(locale));
      const template = page.locator('[data-ai-template]').first();
      const dialog = page.getByRole('dialog');
      const closers = [
        () => page.keyboard.press('Escape'),
        () => dialog.locator('[data-ai-template-cancel]').click(),
        () => dialog.getByRole('button', { name: locale === 'vi' ? 'Đóng' : 'Close' }).click(),
        () =>
          dialog
            .getByRole('button', { name: locale === 'vi' ? 'Thay bản nháp' : 'Replace draft' })
            .click(),
      ];
      for (const close of closers) {
        await template.click();
        await waitForDialogAnimations(page, '[role="dialog"]');
        await close();
        await expect(dialog).not.toBeVisible();
        await expect(template).toBeFocused();
      }
      await page.locator('[data-ai-history-tab]').click();
      const view = page.locator('[data-ai-version-view]').first();
      await view.click();
      await waitForDialogAnimations(page, '[role="dialog"]');
      await page.keyboard.press('Escape');
      await expect(dialog).not.toBeVisible();
      await expect(view).toBeFocused();
    });
    test('a dismissed conflict stays reviewable and focus returns to the control', async ({
      page,
    }) => {
      await page.goto(path(locale, 'conflict'));
      await page.locator('#ai-writing_style').fill('Unsaved conflict fixture guidance.');
      await page.locator('[data-ai-save]').click();
      const dialog = page.getByRole('dialog');
      await waitForDialogAnimations(page, '[role="dialog"]');
      await page.keyboard.press('Escape');
      await expect(dialog).not.toBeVisible();
      const review = page.locator('[data-ai-save-error] button');
      await expect(review).toBeFocused();
      await review.click();
      await waitForDialogAnimations(page, '[role="dialog"]');
      await expect(dialog).toBeVisible();
      await page.keyboard.press('Escape');
      await expect(dialog).not.toBeVisible();
      await expect(review).toBeFocused();
    });
    test('version history takes the full width without the guidance aside', async ({ page }) => {
      await page.goto(path(locale));
      await expect(page.locator('app-ai-settings-version-card')).toBeVisible();
      await page.locator('[data-ai-history-tab]').click();
      await expect(page.locator('app-ai-settings-history')).toBeVisible();
      await expect(page.locator('app-ai-settings-version-card')).toBeHidden();
    });
    for (const theme of THEMES) {
      test('theme, keyboard, template Cancel and narrow read-only: ' + theme, async ({ page }) => {
        await seedStoredTheme(page, theme);
        await page.setViewportSize({ width: 1280, height: 900 });
        await page.goto(path(locale));
        await expect(page.locator('#ai-description')).toBeVisible();
        await expectNoA11yViolations(page, 'ai-settings-' + locale + '-' + theme);
        await page.getByRole('button', { name: /General fixture guidance/ }).click();
        await waitForDialogAnimations(page, '[role="dialog"]');
        const dialog = page.getByRole('dialog');
        await expect(
          dialog.getByRole('button', { name: locale === 'vi' ? 'Hủy' : 'Cancel', exact: true }),
        ).toBeFocused();
        await expectNoA11yViolations(page, 'ai-settings-template-' + locale + '-' + theme);
        await page.keyboard.press('Escape');
        await expect(dialog).not.toBeVisible();
        // The fixture saves English only; two names show the read-only list is translated.
        await page.locator('label[for="ai-language-vi"]').click();
        await page.locator('#ai-writing_style').fill('Retained desktop draft at narrow width.');
        await page.locator('#ai-writing_style').focus();
        await page.setViewportSize({ width: 360, height: 800 });
        await expect(page.locator('#ai-writing_style')).toHaveCount(0);
        await expect(page.locator('app-ai-settings-page')).toContainText(
          'Retained desktop draft at narrow width.',
        );
        await expect(page.locator('[data-ai-save]')).toHaveCount(0);
        // One card per group that holds saved values; the save group has nothing to read.
        await expect(page.locator('section[hlmCard] h3[id^="ai-read-group-"]')).toHaveCount(3);
        await expect(page.locator('#ai-read-group-save')).toHaveCount(0);
        await expect(page.locator('[data-ai-read-languages]')).toHaveText(
          locale === 'vi' ? 'Tiếng Anh, Tiếng Việt' : 'English, Vietnamese',
        );
        // The templates card stays on a phone; its action is disabled and says why.
        await expect(
          page.locator('[data-ai-template]:disabled').first(),
        ).toHaveAccessibleDescription(
          locale === 'vi'
            ? 'Cần màn hình rộng hơn để thay bản nháp.'
            : 'Replacing the draft needs a wider screen.',
        );
        expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(
          true,
        );
        await expectNoA11yViolations(page, 'ai-settings-narrow-' + locale + '-' + theme);
        await page.setViewportSize({ width: 1280, height: 900 });
        await expect(page.locator('#ai-writing_style')).toHaveValue(
          'Retained desktop draft at narrow width.',
        );
      });
    }
  });
}
