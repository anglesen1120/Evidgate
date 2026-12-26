import { expect, test, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import type {} from '../../src/app/core/dev-fixtures/fixture-request-log';
import {
  LOCALES,
  THEMES,
  ORG_ACME,
  ORG_LUMEN,
  PROJECT_CHECKOUT,
  PROJECT_STOREFRONT,
  localePath,
  withVariants,
  seedStoredTheme,
  waitForDialogAnimations,
  type ShellLocale,
} from './support';
import { chooseScope, expectScopeValue, scopeControl } from './scope-controls';

const CASE = 'a4430000-0000-4000-8000-000000000001';
const CONFLICT = 'a4430000-0000-4000-8000-000000000002';
const INVALID = 'a4430000-0000-4000-8000-000000000003';
const FIRST_VERSION = 'a4430000-0000-4000-8000-000000000101';
const ROOT = '018f0000-0000-7000-8000-000000000101';
const TREE_CASE = '018f0000-0000-7000-8000-000000000601';
const AUTHORING = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/authoring`;
async function countLeaveQuestions(page: Page) {
  await page.addInitScript(() => {
    const seen = new WeakSet<Element>();
    let asked = 0;
    new MutationObserver(() => {
      for (const button of document.querySelectorAll('[data-leave-cancel]')) {
        if (seen.has(button)) continue;
        seen.add(button);
        document.documentElement.dataset['leaveQuestions'] = String(++asked);
      }
    }).observe(document, { subtree: true, childList: true });
  });
}
const leaveQuestions = async (page: Page) =>
  Number((await page.locator('html').getAttribute('data-leave-questions')) ?? 0);
const overflow = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
function path(locale: ShellLocale, id = CASE, writable = true, overrides: readonly string[] = []) {
  return withVariants(
    localePath(
      locale,
      '/orgs/' + ORG_ACME + '/projects/' + PROJECT_STOREFRONT + '/authoring/cases/' + id,
    ),
    [
      '?fixture.variant.listPermissions=authoring-editor-' + (writable ? 'write' : 'read'),
      ...overrides,
    ],
  );
}
async function writes(page: Page) {
  return page.evaluate(
    (project) =>
      (window.__evidgateFixtureRequests ?? []).filter(
        (request) =>
          (request.method === 'PATCH' || request.method === 'POST') &&
          new URL(request.url, 'http://127.0.0.1').pathname.startsWith(
            '/v1/projects/' + project + '/authoring/',
          ),
      ),
    PROJECT_STOREFRONT,
  );
}
async function timelineRows(page: Page) {
  return page.locator('app-editor-timeline [data-row-id]').evaluateAll((rows) =>
    rows.map((row) => {
      // The "Current" role moves to the newest row; everything else about a past row is immutable.
      const stored = row.cloneNode(true) as Element;
      stored.querySelector('[data-current-revision]')?.remove();
      return { id: row.getAttribute('data-row-id'), text: stored.textContent };
    }),
  );
}
for (const locale of LOCALES) {
  test.describe('Manual case editor ' + locale, () => {
    test('keyboard edit saves once with the loaded ETag and exposes immutable history', async ({
      page,
    }) => {
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.goto(path(locale));
      await expect(page.locator('#case-title')).toBeVisible();
      await expect(page.locator('#case-step-0-action')).toBeInViewport();
      await expect(page.locator('#case-step-0-expected')).toBeInViewport();
      await page.locator('#case-title').fill('Updated manual case title');
      await page.locator('[data-editor-save]').focus();
      await page.keyboard.press('Enter');
      await expect(page.locator('[data-editor-saved]')).toBeVisible();
      const mutations = await writes(page);
      expect(mutations).toHaveLength(1);
      expect(mutations[0]?.method).toBe('PATCH');
      expect(mutations[0]?.headers['if-match']).toEqual(['"3"']);
      expect(mutations[0]?.headers['idempotency-key']?.[0]).toBeTruthy();
      await expect(page.locator('#case-reason')).toHaveValue('');
      await page.locator('[data-editor-timeline-tab]').click();
      await page.locator('[data-inspect-version]').first().click();
      await expect(page.locator('[data-editor-version-detail]')).toContainText(
        'Updated manual case title',
      );
      await expect(page.locator('[data-editor-version-detail]')).toContainText('sha256:');
    });
    test('412 shows the fresh revision and every draft field survives Escape without a second write', async ({
      page,
    }) => {
      await page.goto(path(locale, CONFLICT));
      const draft = {
        'case-title': 'Unsaved title',
        'case-description': 'Unsaved description',
        'case-precondition': 'Unsaved preconditions',
        'case-step-0-action': 'Unsaved action',
        'case-step-0-expected': 'Unsaved expected',
        'case-step-0-data': 'Unsaved data',
      };
      for (const [id, value] of Object.entries(draft)) await page.locator('#' + id).fill(value);
      await page.locator('[data-editor-save]').click();
      const dialog = page.getByRole('dialog');
      await expect(dialog).toBeVisible();
      await expect(dialog).toContainText('Sign in with a password and MFA');
      await expect(dialog).toContainText('Unsaved title');
      await expect(dialog).toContainText('"4"');
      await page.keyboard.press('Escape');
      await expect(dialog).not.toBeVisible();
      await expect(page.locator('[data-editor-save]')).toBeFocused();
      for (const [id, value] of Object.entries(draft))
        await expect(page.locator('#' + id)).toHaveValue(value);
      // The refusal stays readable after the comparison is closed, also while typing on.
      const note = page.locator('[data-editor-outdated]');
      await page.locator('#case-title').fill('Unsaved title, edited');
      await expect(note).toBeVisible();
      const compare = note.getByRole('button');
      await compare.focus();
      await page.keyboard.press('Enter');
      await expect(dialog).toContainText('Unsaved title, edited');
      await expect(dialog).toContainText('Sign in with a password and MFA');
      await page.keyboard.press('Escape');
      await expect(compare).toBeFocused();
      expect(await writes(page)).toHaveLength(1);
    });
    test('422 keeps the draft and links errors to refused fields', async ({ page }) => {
      await page.goto(path(locale, INVALID));
      await page.locator('#case-title').fill('Refused draft title');
      await page.locator('#case-step-0-action').fill('Refused draft action');
      await page.locator('[data-editor-save]').click();
      await expect(page.locator('#case-errors')).toBeVisible();
      await expect(page.locator('#case-title')).toHaveAttribute('aria-invalid', 'true');
      await expect(page.locator('#case-step-0-action')).toHaveAttribute('aria-invalid', 'true');
      await expect(page.locator('#case-title')).toHaveValue('Refused draft title');
      expect(await writes(page)).toHaveLength(1);
    });
    test('503 retains every edited field and respects Retry-After without automatic writes', async ({
      page,
    }) => {
      await page.goto(path(locale, CASE, true, ['?fixture.variant.updateManualCase=unavailable']));
      const draft = {
        'case-title': 'Unavailable draft',
        'case-description': 'Retained description',
        'case-precondition': 'Retained precondition',
        'case-step-0-action': 'Retained action',
        'case-step-0-expected': 'Retained expected result',
        'case-step-0-data': 'Retained data',
      };
      for (const [id, value] of Object.entries(draft)) await page.locator('#' + id).fill(value);
      await page.locator('[data-editor-save]').click();
      await expect(page.locator('app-retry-after')).toBeVisible();
      for (const [id, value] of Object.entries(draft))
        await expect(page.locator('#' + id)).toHaveValue(value);
      expect(await writes(page)).toHaveLength(1);
    });
    for (const [variant, requestId] of [
      ['forbidden', 'a4430000-0000-4000-8000-000000000910'],
      ['retired', 'a4430000-0000-4000-8000-000000000911'],
    ] as const) {
      test(`a ${variant} save refusal stays while typing until retried or dismissed`, async ({
        page,
      }) => {
        await page.goto(path(locale, CASE, true, ['?fixture.variant.updateManualCase=' + variant]));
        const save = page.locator('[data-editor-save]');
        const refusal = page.locator('app-editor-save-bar');
        const dismiss = page.locator('[data-editor-refusal-dismiss]');
        await page.locator('#case-title').fill('Refused title');
        await save.click();
        await expect(refusal).toContainText(requestId);
        await page.locator('#case-title').fill('Refused title, edited');
        await page.locator('#case-reason').fill('Typed after the refusal');
        await expect(refusal).toContainText(requestId);
        await expect(dismiss).toBeVisible();
        await save.click();
        await expect.poll(async () => (await writes(page)).length).toBe(2);
        await expect(refusal).toContainText(requestId);
        await dismiss.focus();
        await page.keyboard.press('Enter');
        await expect(refusal).not.toContainText(requestId);
        await expect(dismiss).toHaveCount(0);
        await expect(save).toBeFocused();
        await expect(page.locator('#case-title')).toHaveValue('Refused title, edited');
        expect(await writes(page)).toHaveLength(2);
      });
    }
    test('write denial explains disabled Save while read denial exposes no content', async ({
      page,
    }) => {
      await page.goto(path(locale, CASE, false));
      await expect(page.locator('[data-editor-save]')).toBeDisabled();
      await expect(page.locator('#case-write-reason')).toContainText(
        /permission to edit test content|cần quyền soạn nội dung kiểm thử/,
      );
      for (const control of [
        '#case-priority',
        '[data-step-up="1"]',
        '[data-step-down="0"]',
        '[data-step-remove="0"]',
        '[data-step-add]',
      ]) {
        await expect(page.locator(control)).toBeDisabled();
        await expect(page.locator(control)).toHaveAccessibleDescription(
          /permission to edit test content|cần quyền soạn nội dung kiểm thử/,
        );
      }
      await page.locator('[data-editor-timeline-tab]').click();
      await page.locator('[data-inspect-version]').first().click();
      await expect(page.locator('[data-restore-open]')).toBeDisabled();
      expect(await writes(page)).toHaveLength(0);
      await page.goto(path(locale, CASE, true, ['?fixture.variant.getManualCase=forbidden']));
      await expect(page.locator('app-forbidden-pattern')).toBeVisible();
      await expect(page.locator('#case-title')).toHaveCount(0);
    });
    test('steps add, reorder and remove through the keyboard and navigation warns before discarding', async ({
      page,
    }) => {
      await page.goto(path(locale));
      await page.locator('[data-step-add]').focus();
      await page.keyboard.press('Enter');
      const actions = page.locator('[data-step-field][id$="-action"]');
      const last = actions.last();
      await expect(last).toBeFocused();
      await last.fill('Keyboard-added step');
      const index = (await actions.count()) - 1;
      await page
        .locator('#case-step-' + index + '-expected')
        .fill('Keyboard-added expected result');
      await page.locator('[data-step-up="' + index + '"]').focus();
      await page.keyboard.press('Enter');
      await expect(page.locator('#case-step-' + (index - 1) + '-action')).toHaveValue(
        'Keyboard-added step',
      );
      await expect(page.locator('[data-step-up="' + (index - 1) + '"]')).toBeFocused();
      // The last position disables "Move down", so focus has to land on the step's other move.
      await page.locator('[data-step-down="' + (index - 1) + '"]').focus();
      await page.keyboard.press('Enter');
      await expect(page.locator('[data-step-up="' + index + '"]')).toBeFocused();
      await page.keyboard.press('Enter');
      await expect(page.locator('[data-step-up="' + (index - 1) + '"]')).toBeFocused();
      await page.locator('[data-step-remove="' + (index - 1) + '"]').focus();
      await page.keyboard.press('Enter');
      await expect(page.locator('#case-step-' + (index - 1) + '-action')).toBeFocused();
      await page.locator('#case-title').fill('Draft protected from navigation');
      const overview = page.locator('a[href$="/overview"]').first();
      await overview.focus();
      await page.keyboard.press('Enter');
      const keep = page.getByRole('alertdialog').getByRole('button', {
        name: locale === 'vi' ? 'Tiếp tục chỉnh sửa' : 'Keep editing',
        exact: true,
      });
      await expect(keep).toBeFocused();
      await page.keyboard.press('Enter');
      await expect(overview).toBeFocused();
      await expect(page.locator('#case-title')).toHaveValue('Draft protected from navigation');
      expect(await writes(page)).toHaveLength(0);
    });
    test('unsaved text is asked about exactly once for every way out', async ({ page }) => {
      await countLeaveQuestions(page);
      await page.setViewportSize({ width: 1440, height: 900 });
      // Entered from the feature tree, so the browser's Back button stays inside the application.
      await page.goto(
        withVariants(localePath(locale, AUTHORING), ['?fixture.variant.getManualCase=from-table']),
      );
      await page.locator('[data-scope="' + ROOT + '"]').click();
      await page
        .locator('app-authoring-case-rows a[data-case-view][href*="' + TREE_CASE + '"]')
        .click();
      await page.locator('#case-title').fill('Draft that must survive');
      const cancel = page.locator('[data-leave-cancel]');
      const stays = async (asked: number) => {
        await expect(cancel).toBeFocused();
        await page.keyboard.press('Escape');
        await expect(page.getByRole('alertdialog')).toHaveCount(0);
        await expect(page).toHaveURL(new RegExp('/authoring/cases/' + TREE_CASE));
        await expect(page.locator('#case-title')).toHaveValue('Draft that must survive');
        await expect(page.locator('[data-editor-save]')).toBeEnabled();
        expect(await leaveQuestions(page)).toBe(asked);
      };
      await page.locator('[data-editor-tree-link]').focus();
      await page.keyboard.press('Enter');
      await stays(1);
      await expect(page.locator('[data-editor-tree-link]')).toBeFocused();
      await page.goBack();
      await stays(2);
      await chooseScope(page, scopeControl(page, 1), PROJECT_CHECKOUT);
      await stays(3);
      await expectScopeValue(scopeControl(page, 1), PROJECT_STOREFRONT);
      await expect(scopeControl(page, 1)).toBeFocused();
      await chooseScope(page, scopeControl(page, 0), ORG_LUMEN);
      await stays(4);
      await expectScopeValue(scopeControl(page, 0), ORG_ACME);
      await expectScopeValue(scopeControl(page, 1), PROJECT_STOREFRONT);
      await expect(page.locator('[data-editor-scope-lost]')).toHaveCount(0);
      await chooseScope(page, scopeControl(page, 1), PROJECT_CHECKOUT);
      await page.getByRole('alertdialog').locator('[data-leave-discard]').click();
      await expect(page.locator('app-authoring-editor')).toHaveCount(0);
      expect(await leaveQuestions(page)).toBe(5);
      expect(await writes(page)).toHaveLength(0);
    });
    test('the record strip is two by two on a phone and preconditions use the full width', async ({
      page,
    }) => {
      await page.setViewportSize({ width: 390, height: 844 });
      await page.goto(path(locale));
      await expect(page.locator('[data-editor-node-path]')).toBeVisible();
      const cells = page.locator('app-editor-record-summary dl').first().locator(':scope > div');
      const boxes = await cells.evaluateAll((all) =>
        all.map((cell) => {
          const box = cell.getBoundingClientRect();
          return { x: Math.round(box.x), y: Math.round(box.y) };
        }),
      );
      expect(boxes).toHaveLength(4);
      expect(boxes[1]?.y).toBe(boxes[0]?.y);
      expect(boxes[3]?.y).toBe(boxes[2]?.y);
      expect(boxes[2]?.x).toBe(boxes[0]?.x);
      expect(boxes[2]?.y).toBeGreaterThan(boxes[0]?.y ?? 0);
      // Each card's icon sits above its label here, and beside it once the strip is one row.
      const iconsAbove = () =>
        cells.evaluateAll((all) =>
          all.map((cell) => {
            const term = cell.querySelector('dt')!;
            const icon = term.querySelector('app-shell-icon')!;
            // The label is a span or a bare text node, so measure everything after the icon.
            const label = document.createRange();
            label.setStartAfter(icon);
            label.setEnd(term, term.childNodes.length);
            return icon.getBoundingClientRect().bottom <= label.getBoundingClientRect().top + 0.5;
          }),
        );
      expect(await iconsAbove()).toEqual([true, true, true, true]);
      // The read-only values follow the order of the form.
      const values = await page.locator('app-editor-readonly-values dd').allInnerTexts();
      const at = (text: string) => values.findIndex((value) => value.includes(text));
      expect(at('An active membership is seeded.')).toBeLessThan(at('Open the sign-in page'));
      expect(at('Open the sign-in page')).toBeLessThan(at('Covers the password sign-in path'));
      // Longer copy and larger text must stay inside their cell: the strip clips what leaves it.
      const clipped = () =>
        cells.evaluateAll((all) =>
          all.flatMap((cell) =>
            [...cell.querySelectorAll('*')]
              .filter((node) => node.getClientRects().length > 0 && !node.closest('.sr-only'))
              .filter(
                (node) =>
                  node.getBoundingClientRect().right > cell.getBoundingClientRect().right + 0.5,
              )
              .map((node) => node.tagName + ' ' + node.textContent?.trim()),
          ),
        );
      expect(await clipped()).toEqual([]);
      await page
        .locator('app-editor-record-summary')
        .first()
        .evaluate((strip) => {
          const walker = document.createTreeWalker(strip, NodeFilter.SHOW_TEXT);
          for (let node = walker.nextNode(); node; node = walker.nextNode()) {
            const text = node.textContent?.trim() ?? '';
            if (text) node.textContent = text + ' ' + text.slice(0, Math.ceil(text.length * 0.4));
          }
        });
      expect(await clipped()).toEqual([]);
      expect(await overflow(page)).toBeLessThanOrEqual(0);
      await page.addStyleTag({ content: 'html { font-size: 200% !important; }' });
      expect(await clipped()).toEqual([]);
      expect(await overflow(page)).toBeLessThanOrEqual(0);
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.goto(path(locale));
      const width = (id: string) =>
        page.locator(id).evaluate((field) => Math.round(field.getBoundingClientRect().width));
      await expect(page.locator('#case-precondition')).toBeVisible();
      await expect(page.locator('[data-editor-node-path]')).toBeVisible();
      expect(await iconsAbove()).toEqual([false, false, false, false]);
      expect(await width('#case-precondition')).toBe(await width('#case-title'));
      await expect(page.locator('#case-description')).toBeVisible();
      expect(await width('#case-description')).toBe(await width('#case-title'));
    });
    test('no sideways scroll at any width and revision roles are written out', async ({ page }) => {
      for (const width of [1440, 900, 768, 390]) {
        await page.setViewportSize({ width, height: 900 });
        await page.goto(path(locale));
        await expect(page.locator('[data-editor-node-path]')).toBeVisible();
        expect(await overflow(page)).toBeLessThanOrEqual(0);
        await page.locator('[data-editor-timeline-tab]').click();
        const current = page.locator('app-editor-timeline [data-current-revision]');
        if (width >= 768) {
          await expect(current).toHaveCount(1);
          await expect(current).toContainText(locale === 'vi' ? 'Hiện tại' : 'Current');
        }
        await expect(page.locator('app-editor-timeline [data-row-id]').first()).toBeVisible();
        expect(await overflow(page)).toBeLessThanOrEqual(0);
      }
      // Status is a word beside its icon, so it survives without colour.
      await expect(page.locator('app-editor-record-summary app-status-pill')).toContainText(
        locale === 'vi' ? 'Bản nháp' : 'Draft',
      );
      await expect(page.locator('app-editor-record-summary app-status-pill hlm-icon')).toHaveCount(
        1,
      );
    });
    test('restore needs confirmation, appends one id and leaves earlier rows identical', async ({
      page,
    }) => {
      await page.goto(path(locale));
      await page.locator('[data-editor-timeline-tab]').click();
      await expect(page.locator('app-editor-timeline [data-row-id]').first()).toBeVisible();
      const before = await timelineRows(page);
      expect(before.length).toBeGreaterThan(1);
      await page.locator('[data-inspect-version="' + FIRST_VERSION + '"]').click();
      await page.locator('[data-restore-open]').click();
      await waitForDialogAnimations(page, '[role="dialog"]');
      const dialog = page.getByRole('dialog');
      await expect(page.locator('[data-restore-cancel]')).toBeFocused();
      await expect(page.locator('#case-restore-reason')).toBeEnabled();
      expect(await writes(page)).toHaveLength(0);
      await page.keyboard.press('Escape');
      await expect(dialog).not.toBeVisible();
      expect(await writes(page)).toHaveLength(0);
      await page.locator('[data-restore-open]').click();
      await page.locator('[data-restore-confirm]').click();
      await expect(page.locator('#case-restore-reason')).toHaveAttribute('aria-invalid', 'true');
      expect(await writes(page)).toHaveLength(0);
      await page.locator('#case-restore-reason').fill('Back to the reviewed wording');
      await page.locator('[data-restore-confirm]').click();
      await expect(page.locator('[data-editor-restored]')).toBeVisible();
      const after = await timelineRows(page);
      expect(after).toHaveLength(before.length + 1);
      expect(after.slice(1)).toEqual(before);
      await expect(page.locator('app-editor-timeline [data-current-revision]')).toHaveCount(1);
      await expect(
        page.locator('app-editor-timeline [data-row-id="' + after[0]?.id + '"]'),
      ).toContainText(locale === 'vi' ? 'Hiện tại' : 'Current');
      expect(before.some((row) => row.id === after[0]?.id)).toBe(false);
      const mutations = await writes(page);
      expect(mutations).toHaveLength(1);
      expect(mutations[0]?.method).toBe('POST');
      expect(mutations[0]?.headers['if-match']).toBeUndefined();
    });
    for (const theme of THEMES) {
      test(
        'editor and timeline reflow, accessible dialogs and retained draft in ' + theme,
        async ({ page }) => {
          await seedStoredTheme(page, theme);
          await page.setViewportSize({ width: 1280, height: 900 });
          await page.goto(path(locale));
          await expect(page.locator('#case-title')).toBeVisible();
          await expectNoA11yViolations(page, 'authoring-editor-' + locale + '-' + theme);
          const longDraft = 'Long retained draft '.repeat(15);
          await page.locator('#case-title').fill(longDraft);
          await page.locator('#case-title').focus();
          await page.setViewportSize({ width: 360, height: 800 });
          await expect(page.locator('#case-title')).toHaveCount(0);
          await expect(page.locator('app-authoring-editor')).toContainText(longDraft.trim());
          await expect(page.locator('[data-editor-save]')).toHaveCount(0);
          expect(
            await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth),
          ).toBe(true);
          await expectNoA11yViolations(page, 'authoring-editor-narrow-' + locale + '-' + theme);
          await page
            .getByRole('tab', {
              name: locale === 'vi' ? 'Dòng thời gian' : 'Timeline',
              exact: true,
            })
            .click();
          await expect(page.locator('#case-panel-select')).toHaveCount(0);
          await expect(page.locator('app-editor-timeline [data-row-id]').first()).toBeVisible();
          await page.locator('[data-inspect-version]').first().click();
          await expect(page.locator('[data-restore-open]')).toBeDisabled();
          await expectNoA11yViolations(page, 'authoring-timeline-narrow-' + locale + '-' + theme);
          await page.setViewportSize({ width: 1280, height: 900 });
          await page.locator('[data-restore-open]').click();
          await waitForDialogAnimations(page, '[role="dialog"]');
          await expectNoA11yViolations(page, 'authoring-restore-' + locale + '-' + theme);
          await page.setViewportSize({ width: 360, height: 800 });
          await expect(page.getByRole('dialog')).not.toBeVisible();
          expect(await writes(page)).toHaveLength(0);
          await page.setViewportSize({ width: 1280, height: 900 });
          await expect(page.locator('[data-restore-open]')).toBeVisible();
          await expect(page.getByRole('dialog')).not.toBeVisible();
        },
      );
    }
  });
}
