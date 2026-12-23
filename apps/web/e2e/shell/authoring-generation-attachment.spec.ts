// The attachment control of the generation screen in a real browser, over the fixtures build:
// every state at the desktop width and, after a resize, at the phone width where the screen offers
// no change; the keyboard path; and the question before leaving during an upload.
// `EVIDGATE_SHOTS_DIR` keeps a screenshot of each state.
import { expect, test, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  localePath,
  ORG_ACME,
  PROJECT_STOREFRONT,
  withVariants,
  type ShellLocale,
} from './support';

const BASE = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/generation`;
const SHOTS = process.env['EVIDGATE_SHOTS_DIR'];
const DESKTOP = { width: 1440, height: 900 };
const PHONE = { width: 390, height: 844 };

const PDF = {
  name: 'synthetic-requirement.pdf',
  mimeType: 'application/pdf',
  buffer: Buffer.from('%PDF-1.7 synthetic'),
};
const PNG = {
  name: 'synthetic-screen.png',
  mimeType: 'image/png',
  buffer: Buffer.from('synthetic image'),
};

interface State {
  readonly name: string;
  readonly variants?: readonly string[];
  readonly file?: { name: string; mimeType: string; buffer: Buffer };
  readonly phase: string;
  readonly reason?: string;
  /** Selects the feature and asks for the analysis, which is where extraction fails. */
  readonly analyse?: boolean;
  /** A part of the attachment region that shows the state has settled. */
  readonly shows?: string;
}

const upload = (variant: string) => `?fixture.variant.createAuthoringInputUploadUrl=${variant}`;

const STATES: readonly State[] = [
  { name: 'empty', phase: 'empty', shows: '[data-attachment-limit]' },
  {
    name: 'oversized',
    file: { ...PNG, buffer: Buffer.alloc(5 * 1024 * 1024 + 1) },
    phase: 'failed',
    reason: 'oversized',
  },
  {
    name: 'unsupported-type',
    file: { name: 'synthetic-notes.txt', mimeType: 'text/plain', buffer: Buffer.from('notes') },
    phase: 'failed',
    reason: 'unsupported_type',
  },
  {
    name: 'uploading',
    variants: [upload('slow')],
    file: PDF,
    phase: 'uploading',
    shows: '[data-attachment-progress]',
  },
  {
    name: 'upload-refused',
    variants: [upload('refused')],
    file: PDF,
    phase: 'failed',
    reason: 'storage_refused',
  },
  {
    name: 'upload-blocked',
    variants: [upload('blocked')],
    file: PDF,
    phase: 'failed',
    reason: 'storage_blocked',
  },
  {
    name: 'quota',
    variants: [upload('quota')],
    file: PDF,
    phase: 'failed',
    reason: 'quota',
  },
  {
    name: 'denied',
    variants: [upload('denied')],
    file: PDF,
    phase: 'failed',
    reason: 'denied',
  },
  {
    name: 'kind-disabled',
    variants: [upload('disabled')],
    file: PDF,
    phase: 'failed',
    reason: 'kind_disabled',
  },
  {
    name: 'rate-limited',
    variants: [upload('rate-limited')],
    file: PDF,
    phase: 'failed',
    reason: 'rate_limited',
    shows: 'app-retry-after',
  },
  {
    name: 'unavailable',
    variants: [upload('unavailable')],
    file: PDF,
    phase: 'failed',
    reason: 'api_failed',
    shows: 'app-retry-after',
  },
  {
    name: 'scanning',
    variants: ['?fixture.variant.getAuthoringInput=scanning'],
    file: PDF,
    phase: 'scanning',
  },
  {
    name: 'rejected',
    variants: ['?fixture.variant.completeAuthoringInput=rejected'],
    file: PDF,
    phase: 'failed',
    reason: 'rejected',
  },
  {
    name: 'extraction-failed',
    variants: [
      '?fixture.variant.createAuthoringIntake=extraction-failed',
      '?fixture.variant.getAuthoringIntake=extraction-failed',
    ],
    file: PDF,
    phase: 'ready',
    analyse: true,
    shows: '[data-attachment-extraction]',
  },
  { name: 'image-reference', file: PNG, phase: 'ready' },
  { name: 'document-ready', file: PDF, phase: 'ready' },
];

const region = (page: Page) => page.locator('[data-generation-attachment]');

async function open(page: Page, locale: ShellLocale, variants: readonly string[] = []) {
  await page.setViewportSize(DESKTOP);
  await page.goto(withVariants(localePath(locale, BASE), variants));
  await expect(page.locator('[data-attachment-limit]')).toHaveCount(2);
}

async function reach(page: Page, locale: ShellLocale, state: State): Promise<void> {
  await open(page, locale, state.variants);
  if (state.file !== undefined) {
    await page.locator('[data-attachment-input]').setInputFiles(state.file);
  }
  await expect(region(page)).toHaveAttribute('data-phase', state.phase);
  if (state.reason !== undefined) {
    await expect(region(page)).toHaveAttribute('data-reason', state.reason);
  }
  if (state.analyse === true) {
    await page.locator('app-generation-input-stage [role=combobox]').click();
    await page.getByRole('option').first().click();
    await page.locator('[data-generation-analyse]').click();
    // The fixture intake is read after the polling wait, and the refusal shows on the estimate.
    await expect(page.locator('[data-stage-tab="input"]')).toBeVisible();
    await page.waitForTimeout(2_500);
    await page.locator('[data-stage-tab="input"]').click();
  }
  if (state.shows !== undefined) await expect(page.locator(state.shows).first()).toBeVisible();
}

/** Axe, no sideways scroll, and the optional screenshot of one state at the current width. */
async function check(page: Page, label: string): Promise<void> {
  await expectNoA11yViolations(page, label);
  expect(
    await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth),
  ).toBeLessThanOrEqual(0);
  if (SHOTS !== undefined) {
    await page.screenshot({ path: `${SHOTS}/${label.replaceAll(' ', '-')}.png`, fullPage: true });
  }
}

async function tabTo(page: Page, selector: string): Promise<void> {
  for (let step = 0; step < 80; step += 1) {
    await page.keyboard.press('Tab');
    if (await page.evaluate((s) => document.activeElement?.matches(s) === true, selector)) return;
  }
  throw new Error(`Tab never reached ${selector}`);
}

async function chooseByKeyboard(page: Page): Promise<void> {
  await tabTo(page, '[data-attachment-choose]');
  const chooser = page.waitForEvent('filechooser');
  await page.keyboard.press('Enter');
  await (await chooser).setFiles(PDF);
}

for (const locale of ['vi', 'en'] as const) {
  for (const state of STATES) {
    test(`${locale}: attachment ${state.name}`, async ({ page }) => {
      await reach(page, locale, state);
      await region(page).scrollIntoViewIfNeeded();
      await check(page, `${locale} ${state.name} 1440`);

      await page.setViewportSize(PHONE);
      await expect(page.locator('app-desktop-required-notice')).toBeVisible();
      await expect(page.locator('[data-attachment-choose]')).toHaveCount(0);
      await check(page, `${locale} ${state.name} 390`);
    });
  }

  test(`${locale}: removing the attachment asks first`, async ({ page }) => {
    await reach(page, locale, { name: 'remove', file: PDF, phase: 'ready' });
    const dialog = page.locator('[data-remove-dialog]');
    await tabTo(page, '[data-attachment-remove]');
    await page.keyboard.press('Enter');
    await expect(page.locator('[data-remove-keep]')).toBeFocused();
    await check(page, `${locale} remove-question 1440`);
    await page.keyboard.press('Escape');
    await expect(dialog).toHaveCount(0);
    await expect(page.locator('[data-attachment-remove]')).toBeFocused();

    await page.keyboard.press('Enter');
    await expect(page.locator('[data-remove-keep]')).toBeFocused();
    await tabTo(page, '[data-remove-confirm]');
    await page.keyboard.press('Enter');
    await expect(region(page)).toHaveAttribute('data-phase', 'empty');
    await expect(region(page)).toBeFocused();
  });

  test(`${locale}: keyboard upload, cancel, and the question before leaving`, async ({ page }) => {
    await open(page, locale, [upload('slow')]);
    await chooseByKeyboard(page);
    await expect(region(page)).toHaveAttribute('data-phase', 'uploading');
    await tabTo(page, '[data-attachment-cancel]');
    await page.keyboard.press('Enter');
    await expect(region(page)).toHaveAttribute('data-phase', 'empty');
    await expect(region(page)).toBeFocused();

    await chooseByKeyboard(page);
    await expect(region(page)).toHaveAttribute('data-phase', 'uploading');
    const settings = page.locator('[data-generation-settings]');
    await settings.focus();
    await page.keyboard.press('Enter');
    const dialog = page.locator('[data-leave-dialog]');
    await expect(dialog).toBeVisible();
    await expect(page.locator('[data-leave-stay]')).toBeFocused();
    await check(page, `${locale} leave-question 1440`);
    await page.keyboard.press('Escape');
    await expect(dialog).toHaveCount(0);
    await expect(region(page)).toHaveAttribute('data-phase', 'uploading');
    expect(new URL(page.url()).pathname.endsWith('/generation')).toBe(true);

    await settings.click();
    await tabTo(page, '[data-leave-confirm]');
    await page.keyboard.press('Enter');
    await expect(page).not.toHaveURL(/\/generation/);
  });
}
