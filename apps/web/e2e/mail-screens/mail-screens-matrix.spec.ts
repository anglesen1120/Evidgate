// The three changed screens' main states across the design note's matrix: 1440 and 390 px, light
// and dark, vi and en. Each cell must be axe-clean (WCAG 2.2 AA, the same scan the shell axe spec
// uses) and must not scroll sideways. Runs against the PRODUCTION bundle with `page.route`
// answering `/v1/**`; `bypassCSP` lets axe inject its script (the policy itself is covered by
// `e2e/csp.spec.ts` and the csp-enforced walk).
import { expect, test, type Page } from '@playwright/test';

import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  ApiDouble,
  INVITE,
  LOCALES,
  localePath,
  MAGIC,
  overflowsHorizontally,
  seedTheme,
  shot,
  syntheticToken,
  VIEWPORTS,
  type Locale,
  type Theme,
  type ViewportName,
} from './support';

test.use({ bypassCSP: true });

const TOKEN = syntheticToken('matrix');
const SCREENS = ['login', 'magic-ready', 'invite-ready'] as const;
type Screen = (typeof SCREENS)[number];

async function open(page: Page, screen: Screen, locale: Locale): Promise<void> {
  const api = new ApiDouble();
  await api.install(page);
  if (screen === 'login') {
    await page.goto(localePath(locale, '/login'));
    await expect(page.locator('#mail-link-email')).toBeVisible();
  } else if (screen === 'magic-ready') {
    await page.goto(localePath(locale, MAGIC, `#t=${TOKEN}`));
    await expect(page.locator('.submit')).toBeVisible();
  } else {
    await page.goto(localePath(locale, INVITE, `#invite_token=${TOKEN}`));
    await expect(page.locator('.submit')).toBeVisible();
  }
  await expect(page.locator('#link-page-heading, #login-heading').first()).toBeVisible();
  await page.evaluate(async () => {
    await document.fonts.ready;
    await new Promise<void>((resolve) => requestAnimationFrame(() => resolve()));
  });
}

for (const screen of SCREENS) {
  for (const viewport of Object.keys(VIEWPORTS) as ViewportName[]) {
    for (const theme of ['light', 'dark'] as Theme[]) {
      for (const locale of LOCALES) {
        const label = `${screen} ${viewport} ${theme} ${locale}`;
        test(`${label}: axe clean, no horizontal overflow`, async ({ page }) => {
          await page.setViewportSize(VIEWPORTS[viewport]);
          await seedTheme(page, theme);
          await open(page, screen, locale);
          await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
          expect(await overflowsHorizontally(page), `${label} has no horizontal scroll`).toBe(
            false,
          );
          await expectNoA11yViolations(page, label);
          await shot(page, `combo-${screen}-${viewport}-${theme}-${locale}`);
        });
      }
    }
  }
}
