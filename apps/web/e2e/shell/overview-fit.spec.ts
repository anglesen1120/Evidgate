// Fit proof of the overview's usage links and project setup panel in real Chromium against the
// FIXTURES build: targets, placement, text size, keyboard focus, and axe in both themes, including
// the dark theme of the states that `runs-fit-overview-compare.spec.ts` scans in light only.
import { expect, test, type Page } from '@playwright/test';

import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  documentOverflow,
  enlargeText,
  FIT_WIDTHS,
  fitViewport,
  inflateCopy,
  shot,
  shotName,
} from './runs-fit.support';
import { LOCALES, overviewPath, seedStoredTheme, THEMES, withVariants } from './support';

const DASHBOARD = 'fixture.variant.listPermissions=dashboard';
const set = (operation: string, variant: string) => `fixture.variant.${operation}=${variant}`;
const READS = [
  'listRuns',
  'listProjectWaivers',
  'listQuarantineEntries',
  'listAuthoringTree',
  'listManualCases',
  'listAuthoringChanges',
  'getUsageSummary',
  'listAudit',
];
const TOKEN_STATES = [
  { name: 'tokens', variant: 'settings', ready: '[data-dashboard-credentials] li' },
  {
    name: 'tokens-empty',
    variant: 'ok',
    ready: '[data-dashboard-credentials] app-empty-pattern',
  },
  {
    name: 'tokens-forbidden',
    variant: 'onboarding-forbidden',
    ready: '[data-dashboard-setup]',
  },
  {
    name: 'tokens-404',
    variant: 'onboarding-project-not-found',
    ready: '[data-dashboard-credentials] app-error-pattern',
  },
] as const;
const DARK_STATES = [
  {
    name: 'empty',
    variants: [
      ...READS.map((read) => set(read, 'dashboard-empty')),
      set('getAiCredit', 'no-account'),
    ],
    ready: '[data-dashboard-recent] app-empty-pattern',
  },
  {
    name: 'error',
    variants: [
      ...READS.map((read) => set(read, 'dashboard-error')),
      set('getAiCredit', 'unavailable'),
    ],
    ready: '[data-dashboard-recent] app-error-pattern',
  },
  {
    name: 'partial',
    variants: [set('listRuns', 'dashboard-error')],
    ready: '[data-dashboard-recent] app-error-pattern',
  },
  {
    name: 'credit-429',
    variants: [set('getAiCredit', 'rate-limited')],
    ready:
      '[data-dashboard-credit] app-rate-limit-pattern, [data-dashboard-credit] app-error-pattern',
  },
] as const;

async function open(page: Page, path: string): Promise<void> {
  await page.goto(path);
  await expect(page.locator('app-project-overview h1')).toBeVisible();
  await expect(page.locator('app-project-overview [aria-busy="true"]')).toHaveCount(0);
  await page.evaluate(() => document.fonts.ready);
}

/** Every visible text run of the screen that renders below the 12px floor. */
async function smallText(page: Page): Promise<string[]> {
  return page.locator('app-project-overview').evaluate((root) => {
    const small: string[] = [];
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      const text = node.textContent?.trim();
      const parent = node.parentElement;
      if (!text || !parent || parent.getBoundingClientRect().width === 0) continue;
      const size = Number.parseFloat(getComputedStyle(parent).fontSize);
      if (size < 12) small.push(`${size}px "${text.slice(0, 40)}"`);
    }
    return small;
  });
}

for (const locale of LOCALES) {
  for (const theme of THEMES) {
    for (const width of FIT_WIDTHS) {
      test(`overview links and setup panel ${locale} ${theme} ${width}px`, async ({ page }) => {
        await page.setViewportSize(fitViewport(width));
        await seedStoredTheme(page, theme);
        await open(page, withVariants(overviewPath(locale), [DASHBOARD]));
        const usage = page.locator('[data-dashboard-usage]');
        const setup = page.locator('[data-dashboard-setup]');
        await expect(usage.locator('[data-dashboard-usage-links] a')).toHaveCount(2);
        await expect(usage.locator('[data-dashboard-usage-links] a').first()).toHaveAttribute(
          'href',
          /\/orgs\/[^/]+\/usage$/,
        );
        await expect(usage.locator('[data-dashboard-usage-links] a').last()).toHaveAttribute(
          'href',
          /\/projects\/[^/]+\/ai-settings$/,
        );
        await expect(setup.getByRole('link')).toHaveAttribute(
          'href',
          /\/onboarding\/[0-9a-f-]+\?step=2$/,
        );
        const [usageBox, setupBox] = [await usage.boundingBox(), await setup.boundingBox()];
        if (width >= 768) expect(setupBox!.y).toBeCloseTo(usageBox!.y, 0);
        else expect(setupBox!.y).toBeGreaterThanOrEqual(usageBox!.y + usageBox!.height);
        expect(await smallText(page)).toEqual([]);
        expect(await documentOverflow(page)).toBeLessThanOrEqual(0);
        await shot(page, shotName('overview', 'setup', locale, theme, width));
        if (width === 1440 || width === 390) {
          await expectNoA11yViolations(page, `overview setup ${locale} ${theme} ${width}`);
        }
      });
    }
  }
}

for (const width of [1440, 390]) {
  test(`keyboard focus on the new overview links stays visible and uncovered at ${width}px`, async ({
    page,
  }) => {
    await page.setViewportSize(fitViewport(width));
    await open(page, withVariants(overviewPath('en'), [DASHBOARD]));
    const links = page.locator('[data-dashboard-usage-links] a, [data-dashboard-setup] a');
    await expect(links).toHaveCount(3);
    await page.keyboard.press('Tab');
    for (const link of await links.all()) {
      await link.focus();
      const focus = await link.evaluate((node) => {
        const box = node.getBoundingClientRect();
        const style = getComputedStyle(node);
        return {
          ringed: node.matches(':focus-visible') && `${style.boxShadow}${style.outlineStyle}`,
          uncovered: node.contains(
            document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2),
          ),
          height: box.height,
        };
      });
      expect(focus.ringed).not.toBe(false);
      expect(focus.ringed).not.toBe('nonenone');
      expect(focus.uncovered).toBe(true);
      // A link reads as text: it keeps the small control height until a phone's touch target.
      expect(focus.height).toBeGreaterThanOrEqual(width < 768 ? 44 : 32);
    }
  });
}

for (const locale of LOCALES) {
  test(`the setup link opens step 2, which holds the section the hint names ${locale}`, async ({
    page,
  }) => {
    await page.setViewportSize(fitViewport(1440));
    await open(page, withVariants(overviewPath(locale), [DASHBOARD]));
    const setup = page.locator('[data-dashboard-setup]');
    const hint = (await setup.locator('p').first().textContent()) ?? '';
    await setup.getByRole('link').click();
    await expect(page).toHaveURL(/\/onboarding\/[0-9a-f-]+\?step=2$/u);
    await expect(page.getByTestId('onboarding-select-step-2')).toHaveAttribute(
      'aria-current',
      'step',
    );
    const toggle = page.getByTestId('onboarding-ci-toggle');
    await expect(toggle).toBeVisible();
    expect(hint).toContain((await toggle.innerText()).trim());
    await toggle.click();
    await expect(page.locator('#onboarding-ci-panel app-connection-health')).toBeVisible();
    await expect(page.locator('#onboarding-ci-panel app-cli-quickstart')).toBeVisible();
    await shot(page, shotName('overview', 'setup-step2', locale, 'light', 1440));
  });
}

test('keeps the current policy without project setup', async ({ page }) => {
  await page.setViewportSize(fitViewport(390));
  await open(
    page,
    withVariants(overviewPath('en'), [set('listPermissions', 'settings-policy-readonly')]),
  );
  const panel = page.locator('[data-dashboard-setup]');
  await expect(panel.getByRole('heading', { name: 'Release policy' })).toBeVisible();
  await expect(panel.locator('[data-dashboard-policy] dd')).toHaveText(/\S/u);
  await expect(panel.getByRole('link')).toHaveCount(0);
  expect(await smallText(page)).toEqual([]);
  expect(await documentOverflow(page)).toBeLessThanOrEqual(0);
  await shot(page, shotName('overview', 'policy-only', 'en', 'light', 390));
  await expectNoA11yViolations(page, 'overview policy only');
});

for (const state of DARK_STATES) {
  test(`overview ${state.name} state is axe clean in the dark theme`, async ({ page }) => {
    await page.setViewportSize(fitViewport(1440));
    await seedStoredTheme(page, 'dark');
    await open(page, withVariants(overviewPath('en'), [DASHBOARD, ...state.variants]));
    await expect(page.locator(state.ready).first()).toBeVisible();
    await shot(page, shotName('overview', state.name, 'en', 'dark', 1440));
    await expectNoA11yViolations(page, `overview ${state.name} dark`);
  });
}

for (const state of TOKEN_STATES) {
  for (const locale of LOCALES) {
    for (const width of [1440, 390]) {
      test(`overview ${state.name} ${locale} ${width}px`, async ({ page }) => {
        await page.setViewportSize(fitViewport(width));
        const path = withVariants(overviewPath(locale), [
          DASHBOARD,
          set('listIngestTokens', state.variant),
        ]);
        await open(page, path);
        await expect(page.locator(state.ready).first()).toBeVisible();
        const credentials = page.locator('[data-dashboard-credentials]');
        if (state.name === 'tokens-forbidden') await expect(credentials).toHaveCount(0);
        if (state.name === 'tokens') {
          // The status reads as words with an icon, never as a colour alone.
          const pills = credentials.locator('app-status-pill');
          const rows = await credentials.locator('li').count();
          expect(rows).toBe(5);
          // The fixture holds six tokens in no particular order: the oldest one is left out.
          await expect(credentials.locator('li h3').first()).toHaveText('Upload successor');
          await expect(credentials).not.toContainText('Legacy importer');
          await expect(credentials.locator('[data-dashboard-tokens-omitted]')).toBeVisible();
          await expect(pills.locator('.status-pill__label')).toHaveText(Array(rows).fill(/\S/u));
          await expect(pills.locator('.status-pill hlm-icon')).toHaveCount(rows);
          await enlargeText(page);
          await inflateCopy(page);
          expect(await documentOverflow(page)).toBeLessThanOrEqual(0);
          await open(page, path);
          await expect(page.locator(state.ready).first()).toBeVisible();
        }
        expect(await smallText(page)).toEqual([]);
        expect(await documentOverflow(page)).toBeLessThanOrEqual(0);
        expect(await page.content()).not.toMatch(/egt_[A-Za-z0-9]{6,}_|eyJ[A-Za-z0-9_-]{10,}\./u);
        await shot(page, shotName('overview', state.name, locale, 'light', width));
        await expectNoA11yViolations(page, `overview ${state.name} ${locale} ${width}`);
      });
    }
  }
}

test('overview tokens are axe clean in the dark theme', async ({ page }) => {
  await page.setViewportSize(fitViewport(1440));
  await seedStoredTheme(page, 'dark');
  await open(
    page,
    withVariants(overviewPath('en'), [DASHBOARD, set('listIngestTokens', 'settings')]),
  );
  await expect(page.locator('[data-dashboard-credentials] li').first()).toBeVisible();
  await shot(page, shotName('overview', 'tokens', 'en', 'dark', 1440));
  await expectNoA11yViolations(page, 'overview tokens dark');
});

for (const state of [
  { name: 'policy-advisory', variant: 'ok', text: /Advisory/u },
  { name: 'policy-gating', variant: 'enforcing', text: /Gating/u },
  { name: 'policy-none', variant: 'not-found', text: /No policy activated/u },
  { name: 'policy-429', variant: 'rate-limited', text: /./u },
] as const) {
  test(`overview ${state.name} 390px`, async ({ page }) => {
    await page.setViewportSize(fitViewport(390));
    await open(
      page,
      withVariants(overviewPath('en'), [DASHBOARD, set('getPolicyActivation', state.variant)]),
    );
    const line = page.locator('[data-dashboard-policy] dd');
    await expect(line).toHaveText(state.text);
    if (state.name === 'policy-429') await expect(line.locator('app-error-pattern')).toBeVisible();
    else await expect(line.locator('.status-pill hlm-icon')).toHaveCount(1);
    expect(await smallText(page)).toEqual([]);
    expect(await documentOverflow(page)).toBeLessThanOrEqual(0);
    await shot(page, shotName('overview', state.name, 'en', 'light', 390));
    await expectNoA11yViolations(page, `overview ${state.name}`);
  });
}
