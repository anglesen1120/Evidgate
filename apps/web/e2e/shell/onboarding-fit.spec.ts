// The wizard's fit with its mockup where a browser is the only judge: a reload keeps the step on
// screen, both bundles can be finished with the keyboard, every step holds its layout under narrow
// widths, longer copy and larger text, and no command or store ever holds a token value.
import { expect, test, type Page } from '@playwright/test';

import { expectNoA11yViolations } from '../a11y/axe-scan';
import { expectFocusRing, pressTab, STEP_TITLE, stepButton, tabUntil } from './onboarding-keyboard';
import {
  FIXTURE_TOKEN_SECRET,
  openConnectStep,
  revealSlot,
  secretFootprint,
} from './onboarding-connection-support';
import {
  CREATED_PROJECT,
  CREATED_PROJECT_NAME,
  CREATED_PROJECT_SLUG,
  expectCurrentStep,
  nextButton,
  onboardingUrl,
  shell,
  STEP_NUMBERS,
  type OnboardingSeed,
  type StepNumber,
} from './onboarding-support';
import { LOCALES, seedStoredTheme, THEMES, ORG_ACME } from './support';

const WIDTHS = [1440, 900, 768, 390] as const;

/** The screen each step is checked in; step 5 before and after the activation. */
const SCREENS: readonly { readonly step: StepNumber; readonly seed: OnboardingSeed }[] = [
  { step: 1, seed: 'onboarding-project' },
  { step: 2, seed: 'onboarding-project' },
  { step: 3, seed: 'onboarding-project' },
  { step: 4, seed: 'onboarding-run-complete' },
  { step: 5, seed: 'onboarding-evidence' },
  { step: 5, seed: 'onboarding-enabled' },
];

async function openStep(
  page: Page,
  locale: (typeof LOCALES)[number],
  step: StepNumber,
  seed: OnboardingSeed,
): Promise<void> {
  await page.goto(onboardingUrl(locale, seed, CREATED_PROJECT));
  await expect(shell(page)).toBeVisible();
  await stepButton(page, step).click();
  await expectCurrentStep(page, step);
  await expect(page.locator(STEP_TITLE)).toBeVisible();
}

/**
 * The shell picks its layout in a resize handler, so until the next frame a resized page still has
 * the previous width's layout; wait for this width's before measuring.
 */
async function resizeTo(page: Page, width: number, height = 900): Promise<void> {
  await page.setViewportSize({ width, height });
  const layout =
    width < 768 ? '.shell.mobile' : width < 1280 ? '.shell.rail' : '.shell:not(.mobile, .rail)';
  await expect(page.locator(layout)).toBeAttached();
}

/** Nothing may push the page sideways, and no text on screen may be smaller than 12px. */
async function expectLayoutHolds(page: Page, context: string): Promise<void> {
  const found = await page.evaluate(() => {
    const overflow = document.documentElement.scrollWidth - document.documentElement.clientWidth;
    const small: string[] = [];
    const walker = document.createTreeWalker(
      document.querySelector('#main-content') ?? document.body,
      NodeFilter.SHOW_TEXT,
    );
    for (let node = walker.nextNode(); node !== null; node = walker.nextNode()) {
      const element = node.parentElement;
      if (element === null || (node.textContent ?? '').trim() === '') continue;
      const box = element.getBoundingClientRect();
      // A screen-reader-only line is 1px wide and is not read by eye.
      if (box.width <= 1 || !element.checkVisibility()) continue;
      const size = Number.parseFloat(getComputedStyle(element).fontSize);
      if (size < 12) small.push(`${size}px ${(node.textContent ?? '').trim().slice(0, 40)}`);
    }
    return { overflow, small };
  });
  expect(found.overflow, `${context}: the page scrolls sideways`).toBeLessThanOrEqual(0);
  expect(found.small, `${context}: text below 12px`).toEqual([]);
}

/** Lengthens every text the step renders by 40 %, the room a longer translation needs. */
async function padCopy(page: Page): Promise<void> {
  await page.evaluate(() => {
    const walker = document.createTreeWalker(
      document.querySelector('app-onboarding-shell') ?? document.body,
      NodeFilter.SHOW_TEXT,
    );
    for (let node = walker.nextNode(); node !== null; node = walker.nextNode()) {
      const text = (node.textContent ?? '').trim();
      if (text === '' || node.parentElement?.closest('pre, code, svg') !== null) continue;
      node.textContent = `${node.textContent} ${'ngô '.repeat(Math.ceil((text.length * 0.4) / 4))}`;
    }
  });
}

test.describe('a reload keeps the step on screen', () => {
  for (const locale of LOCALES) {
    for (const step of STEP_NUMBERS) {
      test(`step ${step}, ${locale} bundle`, async ({ page }) => {
        await openStep(page, locale, step, 'onboarding-project');

        await page.reload();

        await expect(shell(page)).toBeVisible();
        await expectCurrentStep(page, step);
        await expect(page.locator(STEP_TITLE)).toBeVisible();
      });
    }
  }
});

test.describe('the wizard finishes with the keyboard only', () => {
  for (const locale of LOCALES) {
    test(`from an empty organisation to the project, ${locale} bundle`, async ({ page }) => {
      await page.goto(onboardingUrl(locale, 'onboarding-empty'));
      await expectCurrentStep(page, 1);
      const title = page.locator(STEP_TITLE);

      await tabUntil(page, '#onboarding-project-name');
      await page.keyboard.type(CREATED_PROJECT_NAME);
      await tabUntil(page, '#onboarding-project-slug');
      await page.keyboard.type(CREATED_PROJECT_SLUG);
      await page.keyboard.press('Enter');
      await expectCurrentStep(page, 2);
      await expect(title).toBeFocused();

      // The optional credential step needs no token; steps 3 and 4 wait for a run and are skipped.
      const moves = [
        ['[data-testid="onboarding-next"]', 3],
        ['[data-testid="onboarding-skip"]', 4],
        ['[data-testid="onboarding-skip"]', 5],
      ] as const;
      for (const [control, step] of moves) {
        await tabUntil(page, control);
        await expectFocusRing(page, `the control before step ${step}`);
        await page.keyboard.press('Enter');
        await expectCurrentStep(page, step);
        await expect(title, `focus lands on the heading of step ${step}`).toBeFocused();
      }

      await tabUntil(page, '[data-testid="onboarding-complete"]');
      await expectFocusRing(page, 'Open project');
      await page.keyboard.press('Enter');
      await expect
        .poll(() => new URL(page.url()).pathname)
        .toBe(`/${locale}/orgs/${ORG_ACME}/projects/${CREATED_PROJECT}/overview`);
    });
  }
});

test.describe('every step holds its layout and is axe clean', () => {
  for (const locale of LOCALES) {
    for (const theme of THEMES) {
      for (const { step, seed } of SCREENS) {
        test(`step ${step} (${seed}), ${locale} bundle, ${theme}`, async ({ page }) => {
          await seedStoredTheme(page, theme);
          await openStep(page, locale, step, seed);

          for (const width of WIDTHS) {
            await resizeTo(page, width);
            await expectLayoutHolds(page, `step ${step} at ${width}`);
          }
          for (const width of [1440, 390] as const) {
            await resizeTo(page, width);
            await expectNoA11yViolations(page, `onboarding step ${step} ${locale}/${theme}`);
          }
        });
      }
    }

    for (const { step, seed } of SCREENS) {
      test(`step ${step} (${seed}) with longer copy and 200 % text, ${locale} bundle`, async ({
        page,
      }) => {
        await openStep(page, locale, step, seed);
        await padCopy(page);
        for (const width of WIDTHS) {
          await resizeTo(page, width);
          await expectLayoutHolds(page, `step ${step}, copy +40 %, at ${width}`);
        }
        await page.addStyleTag({ content: 'html { font-size: 200% !important; }' });
        for (const width of WIDTHS) {
          await resizeTo(page, width);
          await expectLayoutHolds(page, `step ${step}, text 200 %, at ${width}`);
        }
      });
    }
  }

  test('each Tab stop of every step is on screen and uncovered at 390px', async ({ page }) => {
    for (const { step, seed } of SCREENS) {
      // The step is chosen at the wide size, where its button is on screen.
      await page.setViewportSize({ width: 1440, height: 900 });
      await openStep(page, 'en', step, seed);
      await resizeTo(page, 390, 844);
      await page.locator(STEP_TITLE).focus();
      for (let stop = 0; stop < 30; stop += 1) {
        await pressTab(page);
        const hidden = await page.evaluate(() => {
          const element = document.activeElement;
          if (element === null || element.closest('#main-content') === null) return null;
          const box = element.getBoundingClientRect();
          const x = Math.min(Math.max(box.left + box.width / 2, 0), window.innerWidth - 1);
          const y = Math.min(Math.max(box.top + box.height / 2, 0), window.innerHeight - 1);
          const top = document.elementFromPoint(x, y);
          const uncovered = top !== null && (element.contains(top) || top.contains(element));
          return uncovered ? '' : `${element.tagName} ${element.textContent?.trim().slice(0, 40)}`;
        });
        if (hidden === null) break;
        expect(hidden, `step ${step}: a focused control is covered`).toBe('');
      }
    }
  });
});

test.describe('a failed load and a failed copy say so', () => {
  test('a rate-limited load shows the request id and holds the retry', async ({ page }) => {
    await page.goto(
      `${onboardingUrl('en', 'onboarding-enabled', CREATED_PROJECT)}&fixture.variant.getPolicyActivation=rate-limited`,
    );

    const retry = page.getByTestId('onboarding-retry');
    await expect(retry).toBeDisabled();
    await expect(retry).toHaveAttribute('aria-describedby', 'onboarding-retry-wait');
    await expect(page.locator('#onboarding-retry-wait')).toContainText(/\d+ s/);
    await expect(shell(page)).toContainText('018f0000-0000-7000-8000-00000000a10e');
    await expectNoA11yViolations(page, 'onboarding load refused');
  });

  test('a refused clipboard is named and leaves the command selected for a manual copy', async ({
    page,
  }) => {
    await openStep(page, 'en', 3, 'onboarding-project');
    await page.evaluate(() => {
      navigator.clipboard.writeText = () => Promise.reject(new Error('refused'));
    });
    const copy = page.locator('app-command-snippet button').first();

    await copy.click();

    await expect(page.locator('app-command-snippet [role="status"]').first()).not.toHaveText('');
    await expect(page.locator('app-command-snippet pre').first()).toBeFocused();
  });
});

test.describe('no token value reaches a command, a store or the console', () => {
  test('the value stays in its one-time reveal and leaves with it', async ({ page }) => {
    const logged: string[] = [];
    page.on('console', (message) => logged.push(message.text()));
    await page.goto(onboardingUrl('en', 'onboarding-project'));
    await openConnectStep(page);
    await page.locator('#connect-token-name').fill('CI upload (fit)');
    await page.locator('#connect-token-name').press('Enter');
    await expect(revealSlot(page)).toBeVisible();

    const open = await secretFootprint(page, FIXTURE_TOKEN_SECRET);
    expect(open.outside).toEqual([]);
    for (const command of await page.locator('pre').allInnerTexts()) {
      expect(command).not.toContain('egt_');
    }

    await page.locator('[data-testid="reveal-dismiss"]').click();
    await stepButton(page, 3).click();
    await expectCurrentStep(page, 3);
    for (const command of await page.locator('pre').allInnerTexts()) {
      expect(command).not.toContain('egt_');
    }
    const closed = await secretFootprint(page, FIXTURE_TOKEN_SECRET);
    expect([...closed.holders, ...closed.outside]).toEqual([]);
    expect(logged.join('\n')).not.toContain('egt_');
    await expect(nextButton(page)).toBeDisabled();
  });
});
