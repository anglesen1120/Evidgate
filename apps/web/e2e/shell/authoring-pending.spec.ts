import { expect, test, type Locator, type Page } from '@playwright/test';
import addFormats from 'ajv-formats';
import Ajv2020 from 'ajv/dist/2020';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import changeSchema from '../../../../contracts/schemas/authoring-change.v1.json';
import caseFixture from '../../../../fixtures/web-api/authoring-editor-case/input.json';
import appliedFixture from '../../../../fixtures/web-api/authoring-pending-apply/input.json';
import {
  FIXTURE_REQUEST_LOG,
  type FixtureCallRecord,
} from '../../src/app/core/dev-fixtures/fixture-request-log';
import {
  localePath,
  LOCALES,
  ORG_ACME,
  PROJECT_STOREFRONT,
  seedStoredTheme,
  THEMES,
  waitForDialogAnimations,
  withVariant,
  withVariants,
  type ShellLocale,
} from './support';

const base = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/pending-changes`;
const COMMENT = '018f0000-0000-7000-8000-00000000cd01';
const DELETE = '018f0000-0000-7000-8000-00000000cd02';
const MERGE = '018f0000-0000-7000-8000-00000000cd03';
const SPLIT = '018f0000-0000-7000-8000-00000000cd04';
const ITEM = caseFixture.body.checklist_item_id;
/** A second item of the checklist-item fixtures; the fixture case sits on the first. */
const OTHER_ITEM = 'a7130000-0000-4000-c000-000000000002';
const ajv = new Ajv2020({ strict: false });
addFormats(ajv);
const matchesChangeSchema = ajv.compile(changeSchema);
/** The editor of the fixture case, whose checklist review tab queues against `ITEM`. */
function reviewCase(locale: ShellLocale): string {
  const path = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/authoring/cases/${caseFixture.body.case_id}`;
  return withVariants(localePath(locale, path), [
    '?fixture.variant.listPermissions=authoring-editor-write',
    '?fixture.variant.listAuthoringChanges=ok',
  ]);
}
async function queueBodies(page: Page): Promise<unknown[]> {
  const bodies = await page.evaluate(
    (key) =>
      (window[key] ?? [])
        .filter(
          (record) =>
            record.method === 'POST' &&
            new URL(record.url, location.origin).pathname.endsWith('/authoring/changes'),
        )
        .map((record) => String(record.body)),
    FIXTURE_REQUEST_LOG,
  );
  return bodies.map((body): unknown => JSON.parse(body));
}
async function noSidewaysScroll(page: Page): Promise<void> {
  // The shell swaps layouts after a resize, so the width settles a moment later.
  await expect
    .poll(() => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
    .toBe(true);
}
async function calls(page: Page): Promise<FixtureCallRecord[]> {
  return page.evaluate(
    (key) =>
      (window[key] ?? []).filter((record) =>
        new URL(record.url, location.origin).pathname.endsWith('/authoring/changes:apply'),
      ),
    FIXTURE_REQUEST_LOG,
  );
}
async function queuedIds(page: Page): Promise<string[]> {
  return page
    .locator('[data-pending-change-id]')
    .evaluateAll((elements) =>
      elements.map((element) => element.getAttribute('data-pending-change-id') ?? ''),
    );
}
async function keyboardTo(page: Page, target: Locator): Promise<void> {
  for (let step = 0; step < 160; step++) {
    if (await target.evaluate((element) => element === document.activeElement)) return;
    await page.keyboard.press('Tab');
  }
  await expect(target).toBeFocused();
}
async function press(page: Page, target: Locator, key = 'Enter'): Promise<void> {
  await keyboardTo(page, target);
  await page.keyboard.press(key);
}
async function expectFocusWithin(container: Locator): Promise<void> {
  await expect
    .poll(() => container.evaluate((element) => element.contains(document.activeElement)))
    .toBe(true);
}
async function openReviewTab(page: Page): Promise<Locator> {
  const editor = page.locator('app-authoring-editor');
  await expect(editor.locator('#case-title')).toBeVisible();
  await keyboardTo(page, editor.getByRole('tab', { selected: true }));
  for (const key of ['Home', 'ArrowRight', 'Enter']) await page.keyboard.press(key);
  const tab = editor.locator('app-checklist-review-tab');
  await expect(tab).toBeVisible();
  return tab;
}
/** Previews the one change queued on `ITEM`, then returns its id. */
async function previewQueued(page: Page, tab: Locator, lineage: readonly string[]) {
  const opener = tab.locator('[data-review-change]');
  await expect(opener).toHaveCount(1);
  const changeId = (await opener.getAttribute('data-pending-change-id')) ?? '';
  await press(page, opener);
  const preview = page.locator('[data-pending-preview-content]');
  await expect(preview.locator('[data-pending-preview-lineage] li')).toContainText([...lineage]);
  await page.keyboard.press('Escape');
  await expect(preview).toHaveCount(0);
  await expect(opener).toBeFocused();
  return changeId;
}
/** Applies exactly `changeId` from the queue page and returns the receipt. */
async function applyOnly(page: Page, tab: Locator, changeId: string): Promise<Locator> {
  await press(page, tab.locator('a[href$="/pending-changes"]'));
  await press(page, page.locator('[data-pending-select-all] button'), 'Space');
  await expect(page.locator('[data-pending-selected-count]')).toHaveText('0');
  await press(page, page.getByRole('checkbox', { name: new RegExp(changeId) }), 'Space');
  await press(page, page.locator('[data-pending-apply]'));
  await expect(page.locator('[data-pending-cancel]')).toBeFocused();
  await page.keyboard.press('Tab');
  await page.keyboard.press('Enter');
  const receipt = page.locator('[data-pending-receipt]');
  await expect(receipt.locator('[data-pending-applied-id]')).toHaveCount(1);
  await expect(receipt.locator('[data-pending-applied-id]')).toHaveAttribute(
    'data-pending-applied-id',
    changeId,
  );
  return receipt;
}
/** Which id a lineage starts from and ends at is on screen, not only in the copy button's name. */
async function expectLineageShown(receipt: Locator, [from, to]: [string, string]): Promise<void> {
  const ends = receipt.locator('[data-lineage-end]');
  await expect(ends).toHaveCount(6);
  await expect(ends.locator('> span')).toHaveText([from, to, from, to, from, to]);
  for (const end of await ends.all()) {
    await expect(end.locator('> span')).toBeVisible();
    await expect(end.locator('.preview-value')).toBeVisible();
  }
}
async function selectSupported(page: Page): Promise<void> {
  for (const id of [MERGE, SPLIT]) {
    const box = page.getByRole('checkbox', { name: new RegExp(id) });
    await keyboardTo(page, box);
    await page.keyboard.press('Space');
    await expect(box).not.toBeChecked();
  }
}
for (const locale of LOCALES) {
  for (const theme of THEMES) {
    for (const width of [360, 900, 1280, 1440]) {
      test(`pending queue is readable and confirm-only (${locale}, ${theme}, ${width})`, async ({
        page,
      }) => {
        await page.setViewportSize({ width, height: 900 });
        await seedStoredTheme(page, theme);
        await page.goto(localePath(locale, base));
        await expect(page.locator('main h1')).toHaveCount(1);
        await expect(page.locator('[data-pending-preview]')).toHaveCount(4);
        const pager = page.locator('app-data-table-pager');
        await expect(pager).toHaveCount(1);
        await expect(pager.getByRole('navigation')).toHaveCount(0);
        await expect(pager.locator('.page-range')).toContainText('1–4');
        const beforeIds = await queuedIds(page);
        expect(beforeIds).toEqual([COMMENT, DELETE, MERGE, SPLIT]);
        expect(await calls(page)).toEqual([]);
        if (width >= 900) {
          const rows = page.locator('app-pending-change-table tr[data-row-id]');
          await expect(rows).toHaveCount(4);
          const heights = await rows.evaluateAll((items) =>
            items.map((row) => row.getBoundingClientRect().height),
          );
          expect(heights.every((height) => height >= 56 && height <= 64)).toBe(true);
          await expect(rows.first().locator('[data-pending-preview]')).toBeInViewport({ ratio: 1 });
          if (width === 1440) await expect(rows.last()).toBeInViewport({ ratio: 1 });
        }
        const preview = page.locator('[data-pending-preview]').first();
        await keyboardTo(page, preview);
        await page.keyboard.press('Enter');
        await expect(page.locator('[data-pending-preview-content]')).toContainText(
          'Please confirm the refund wording with support.',
        );
        // Vietnamese once headed this with the word for "purpose".
        await expect(page.locator('[data-pending-preview-content]')).toContainText(
          locale === 'vi' ? 'Mục tiêu' : 'Target item',
        );
        const view = page.getByRole('dialog');
        await expect(view.locator('[data-pending-view-title]')).toBeFocused();
        await waitForDialogAnimations(page, '[role="dialog"]');
        await expectNoA11yViolations(page, `change details ${locale} ${theme} ${width}`);
        await page.keyboard.press('Escape');
        await expect(view).toHaveCount(0);
        await expect(preview).toBeFocused();
        if (width === 360) {
          await expect(page.locator('[data-pending-apply]')).toHaveCount(0);
          await expect(page.locator('[data-pending-discard]')).toHaveCount(0);
          await expect(page.locator('#pending-local-reason')).toHaveCount(0);
          await expect(page.locator('app-desktop-required-notice')).toBeVisible();
        } else {
          await selectSupported(page);
          const apply = page.locator('[data-pending-apply]');
          await expect(apply).toBeEnabled();
          await keyboardTo(page, apply);
          await page.keyboard.press('Enter');
          await expect(page.locator('[data-pending-cancel]')).toBeFocused();
          const dialog = page.getByRole('alertdialog');
          await expect(dialog).toContainText(COMMENT);
          await expect(dialog).toContainText(DELETE);
          await waitForDialogAnimations(page, '[role="alertdialog"]');
          await expectNoA11yViolations(page, `pending consent ${locale} ${theme}`);
          expect(await calls(page)).toEqual([]);
          await page.keyboard.press('Escape');
          await expect(dialog).toHaveCount(0);
          await expect(apply).toBeFocused();
          await page.keyboard.press('Enter');
          await expect(page.locator('[data-pending-cancel]')).toBeFocused();
          await page.keyboard.press('Tab');
          await page.keyboard.press('Enter');
          await expect(page.locator('[data-pending-receipt]')).toBeVisible();
          await expect(page.locator('[data-pending-version]')).toHaveCount(1);
          const receipt = page.locator('[data-pending-receipt]');
          const returned = appliedFixture.body;
          expect(
            await receipt
              .locator('[data-pending-applied-id]')
              .evaluateAll((elements) =>
                elements.map((element) => element.getAttribute('data-pending-applied-id')),
              ),
          ).toEqual(returned.applied_change_ids);
          expect(
            await receipt.locator('[data-pending-version]').evaluateAll((elements) =>
              elements.map((element) => ({
                entity_id: element.getAttribute('data-pending-version-entity'),
                version_no: Number(element.getAttribute('data-pending-version-number')),
              })),
            ),
          ).toEqual(
            returned.versions.map(({ entity_id, version_no }) => ({ entity_id, version_no })),
          );
          expect(await queuedIds(page)).toEqual(
            beforeIds.filter((id) => !returned.applied_change_ids.includes(id)),
          );
          await expect(page.locator('[data-pending-preview]')).toHaveCount(2);
          const written = await calls(page);
          expect(written).toHaveLength(1);
          expect(written[0]?.headers['if-match']).toEqual(['"batch-7"']);
          expect(written[0]?.headers['idempotency-key']?.[0]).toBeTruthy();
          await expect(page.locator('[data-pending-receipt]')).toContainText(COMMENT);
          await expect(page.locator('[data-pending-receipt]')).toContainText(DELETE);
          await expect(page.locator('[data-pending-receipt]')).not.toContainText(MERGE);
          await expect(page.locator('[data-pending-receipt]')).not.toContainText(SPLIT);
        }
        expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(
          true,
        );
        await expectNoA11yViolations(page, `pending queue ${locale} ${theme} ${width}`);
      });
    }
  }
  test(`merge and split apply from the keyboard and the receipt shows lineage (${locale})`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.goto(localePath(locale, base));
    await expect(page.locator('[data-pending-preview]')).toHaveCount(4);
    const apply = page.locator('[data-pending-apply]');
    await keyboardTo(page, apply);
    await page.keyboard.press('Enter');
    await expect(page.locator('[data-pending-cancel]')).toBeFocused();
    await page.keyboard.press('Tab');
    await page.keyboard.press('Enter');
    const receipt = page.locator('[data-pending-receipt]');
    await expect(receipt).toContainText(MERGE);
    await expect(receipt).toContainText(SPLIT);
    await expect(receipt.locator('dl.facts dd > span')).toHaveCount(3);
    await expectLineageShown(
      receipt,
      locale === 'vi' ? ['Từ mục', 'Đến mục'] : ['From item', 'To item'],
    );
    expect(await calls(page)).toHaveLength(1);
    await page.setViewportSize({ width: 390, height: 844 });
    // The shell swaps to its narrow layout after the resize, so the width settles a moment later.
    await expect
      .poll(() => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth))
      .toBe(true);
    await expectNoA11yViolations(page, `pending lineage receipt ${locale}`);
  });
  for (const withMerge of [false, true]) {
    test(`412 keeps every queued id and the reason until explicit reload (${locale}${withMerge ? ', merge selected' : ''})`, async ({
      page,
    }) => {
      await page.setViewportSize({ width: 1280, height: 900 });
      await page.goto(
        withVariant(localePath(locale, base), 'fixture.variant.applyAuthoringChanges=stale'),
      );
      await expect(page.locator('[data-pending-preview]')).toHaveCount(4);
      const beforeIds = await queuedIds(page);
      await page.locator('#pending-local-reason').fill('Keep my local reason');
      if (!withMerge) await selectSupported(page);
      await page.locator('[data-pending-apply]').click();
      await expect(page.locator('[data-pending-cancel]')).toBeFocused();
      const consent = page.getByRole('alertdialog');
      await expect(consent).toContainText(COMMENT);
      if (withMerge) await expect(consent).toContainText(MERGE);
      else await expect(consent).not.toContainText(MERGE);
      await page.locator('[data-pending-confirm]').click();
      await expect(page.getByRole('dialog')).toBeVisible();
      expect(await calls(page)).toHaveLength(1);
      await expect(page.locator('[data-pending-preview]')).toHaveCount(4);
      expect(await queuedIds(page)).toEqual(beforeIds);
      await expect(page.locator('#pending-local-reason')).toHaveValue('Keep my local reason');
      await expect(page.locator('[data-pending-receipt]')).toHaveCount(0);
      await expectNoA11yViolations(page, `pending conflict ${locale}`);
      await page.keyboard.press('Escape');
      await expect(page.getByRole('dialog')).toHaveCount(0);
      expect(await calls(page)).toHaveLength(1);
      expect(await queuedIds(page)).toEqual(beforeIds);
    });
  }

  test(`a refused change is shown as never applied (${locale})`, async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.goto(
      withVariant(localePath(locale, base), 'fixture.variant.applyAuthoringChanges=refused'),
    );
    await expect(page.locator('[data-pending-preview]')).toHaveCount(4);
    await page.locator('[data-pending-apply]').click();
    await page.locator('[data-pending-confirm]').click();
    const pill = page.locator(`tr[data-row-id="${COMMENT}"] app-status-pill`);
    await expect(pill).toContainText(locale === 'vi' ? 'Bị từ chối' : 'Refused');
    await expect(pill.locator('hlm-icon svg')).toBeVisible();
    await expect(page.locator('[data-pending-receipt]')).toHaveCount(0);
    expect(await queuedIds(page)).toEqual([COMMENT, DELETE, MERGE, SPLIT]);
    expect(await calls(page)).toHaveLength(1);
    await expectNoA11yViolations(page, `pending refused ${locale}`);
  });

  test(`an empty queue keeps Apply disabled with its reason beside it (${locale})`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.goto(
      withVariant(localePath(locale, base), 'fixture.variant.listAuthoringChanges=empty'),
    );
    const apply = page.locator('[data-pending-apply]');
    await expect(apply).toBeDisabled();
    await expect(apply).toHaveAttribute('aria-describedby', 'pending-apply-explanation');
    await expect(page.locator('#pending-apply-explanation')).toBeVisible();
    await expectNoA11yViolations(page, `pending empty ${locale}`);
  });

  test(`merge and split are queued from the review tab, previewed and applied by keyboard (${locale})`, async ({
    page,
  }) => {
    const [mergeLabel, splitLabel] = locale === 'vi' ? ['Gộp', 'Tách'] : ['Merge', 'Split'];
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.goto(reviewCase(locale));
    let tab = await openReviewTab(page);
    const dialog = page.locator('[data-queue-dialog]');

    const mergeOpener = tab.locator('[data-review-merge]');
    await press(page, mergeOpener);
    await expectFocusWithin(dialog);
    await press(
      page,
      dialog.getByRole('checkbox', { name: /Declined payment keeps the cart/ }),
      'Space',
    );
    await keyboardTo(page, dialog.locator('#queue-reason'));
    await page.keyboard.type('Same payment path');
    await press(page, dialog.locator('[data-queue-submit]'));
    await expect(dialog).toHaveCount(0);
    await expect(mergeOpener).toBeFocused();
    const merge = {
      target_kind: 'checklist_item',
      target_id: ITEM,
      change_type: 'merge',
      payload: { source_item_ids: [ITEM, OTHER_ITEM], survivor_item_id: ITEM },
      reason: 'Same payment path',
    };
    expect(await queueBodies(page)).toEqual([merge]);
    const mergeId = await previewQueued(page, tab, [OTHER_ITEM]);
    let receipt = await applyOnly(page, tab, mergeId);
    await expect(receipt.locator('dl.facts dd > span')).toHaveText([mergeLabel]);
    await expect(receipt).toContainText(OTHER_ITEM);
    await expect(receipt).toContainText(ITEM);

    // The server refuses a second structural change on an item, so the split follows the apply.
    await page.goBack();
    tab = await openReviewTab(page);
    const splitOpener = tab.locator('[data-review-split]');
    await press(page, splitOpener);
    await expectFocusWithin(dialog);
    await keyboardTo(page, dialog.locator('#split-title-0'));
    await page.keyboard.type('Password sign-in');
    await keyboardTo(page, dialog.locator('#split-description-0'));
    await page.keyboard.type('Email and password');
    const priority = dialog.locator('#split-priority-0');
    await press(page, priority);
    // Arrow keys act once the open list has highlighted its current value.
    await expect(page.locator('[role="option"][data-highlighted]')).toHaveCount(1);
    for (const key of ['ArrowDown', 'ArrowDown']) await page.keyboard.press(key);
    const high = page.getByRole('option').nth(2);
    await expect(high).toHaveAttribute('data-highlighted', '');
    const highLabel = await high.innerText();
    await page.keyboard.press('Enter');
    await expect(priority).toHaveText(highLabel);
    await keyboardTo(page, dialog.locator('#split-title-1'));
    await page.keyboard.type('Single sign-on');
    await press(page, dialog.locator('[data-queue-submit]'));
    await expect(dialog).toHaveCount(0);
    await expect(splitOpener).toBeFocused();
    const split = {
      target_kind: 'checklist_item',
      target_id: ITEM,
      change_type: 'split',
      payload: {
        new_items: [
          { title: 'Password sign-in', description: 'Email and password', priority: 'high' },
          { title: 'Single sign-on' },
        ],
      },
    };
    const sent = await queueBodies(page);
    expect(sent).toEqual([merge, split]);
    for (const body of sent) {
      expect(matchesChangeSchema(body), ajv.errorsText(matchesChangeSchema.errors)).toBe(true);
    }
    const splitId = await previewQueued(page, tab, ['Password sign-in', 'Single sign-on']);
    receipt = await applyOnly(page, tab, splitId);
    await expect(receipt.locator('dl.facts dd > span')).toHaveText([splitLabel, splitLabel]);
  });

  test(`a refused merge is scrolled into view and focused (${locale})`, async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 720 });
    await page.goto(
      withVariant(reviewCase(locale), 'fixture.variant.queueAuthoringChange=duplicate'),
    );
    const tab = await openReviewTab(page);
    const dialog = page.locator('[data-queue-dialog]');
    await press(page, tab.locator('[data-review-merge]'));
    await waitForDialogAnimations(page, '[data-queue-dialog]');
    await press(page, dialog.locator('#merge-item-1'), 'Space');
    await press(page, dialog.locator('[data-queue-submit]'));
    const refusal = dialog.locator('[data-queue-refusal]');
    await expect(refusal).toBeFocused();
    await expect(refusal).toBeInViewport({ ratio: 1 });
    // In the viewport is not enough: the sticky footer paints over the end of the scroll area.
    const footer = await dialog.locator('[data-slot="dialog-footer"]').boundingBox();
    const box = await refusal.boundingBox();
    expect(box!.y + box!.height).toBeLessThanOrEqual(footer!.y);
  });
  for (const theme of THEMES) {
    test(`merge and split queue dialogs pass axe without sideways scroll (${locale}, ${theme})`, async ({
      page,
    }) => {
      await seedStoredTheme(page, theme);
      await page.setViewportSize({ width: 1280, height: 900 });
      await page.goto(reviewCase(locale));
      const tab = await openReviewTab(page);
      const dialog = page.locator('[data-queue-dialog]');
      for (const kind of ['merge', 'split']) {
        const opener = tab.locator(`[data-review-${kind}]`);
        await press(page, opener);
        await expectFocusWithin(dialog);
        await waitForDialogAnimations(page, '[data-queue-dialog]');
        await expectNoA11yViolations(page, `queue ${kind} dialog ${locale} ${theme}`);
        // An empty submit keeps the dialog open with its errors.
        await press(page, dialog.locator('[data-queue-submit]'));
        await expectNoA11yViolations(page, `queue ${kind} errors ${locale} ${theme}`);
        // 768px is the narrowest width that offers the dialog.
        await page.setViewportSize({ width: 768, height: 900 });
        await noSidewaysScroll(page);
        expect(await dialog.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true);
        // Below it the open dialog closes and the tab is read-only.
        await page.setViewportSize({ width: 390, height: 844 });
        await expect(dialog).toHaveCount(0);
        await expect(opener).toHaveCount(0);
        await noSidewaysScroll(page);
        await expectNoA11yViolations(page, `review tab 390px ${locale} ${theme}`);
        await page.setViewportSize({ width: 1280, height: 900 });
        await expect(opener).toBeVisible();
      }
      expect(await queueBodies(page)).toEqual([]);
    });
  }
}
