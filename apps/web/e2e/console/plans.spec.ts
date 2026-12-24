// The plans screen in the built console: each state once, the main ones in every width, theme and
// language, and the zoom equivalents. `PLAN_SHOTS` names a folder for the screenshots.
import { expect, test, type BrowserContext, type Page } from '@playwright/test';

import {
  expectSoundScreen,
  screenStrings,
  sidewaysOverflow,
  unreachable,
  untranslated,
  watchProblems,
} from './checks';
import { OperatorMock } from './operator-mock';
import {
  openOrg,
  openPlans,
  ORG_SELECT,
  PLAN_DATA,
  PLAN_SELECT,
  PLAN_STATES,
  type PlanState,
  REVIEW,
} from './plans-states';
import { CONSENT, type Locale } from './states';

const WIDTHS = [
  { width: 1440, height: 900 },
  { width: 390, height: 844 },
];
const ZOOMS = [
  { zoom: '200%', width: 720, height: 450 },
  { zoom: '400%', width: 360, height: 225 },
];
const THEMES = ['light', 'dark'] as const;
const MAIN = ['plans-default', 'plans-confirm-assign', 'plans-stale'];
const SHOTS = process.env['PLAN_SHOTS'];

async function render(context: BrowserContext, state: PlanState, locale: Locale) {
  const page: Page = await context.newPage();
  const problems = await watchProblems(page);
  const mock = await OperatorMock.install(page);
  await state.drive(page, mock, locale);
  await expect(page.locator('html')).toHaveAttribute('lang', locale);
  return { page, problems };
}

async function shoot(page: Page, name: string): Promise<void> {
  if (SHOTS) await page.screenshot({ path: `${SHOTS}/${name}.png`, fullPage: true });
}

const withoutData = (strings: readonly string[]) =>
  strings.map((text) => text.replace(PLAN_DATA, '').trim()).filter(Boolean);

/** Opens a closed select and takes its first option without the pointer. */
async function takeFirst(page: Page, select: string): Promise<void> {
  await page.locator(select).focus();
  await page.keyboard.press('Enter');
  // Enter does nothing until the list has highlighted an option.
  await expect(page.locator('hlm-select-item[data-highlighted]')).toBeVisible();
  await page.keyboard.press('Enter');
  await expect(page.locator('hlm-select-item')).toHaveCount(0);
}

test('a plan is chosen, reviewed and dismissed from the keyboard, and focus returns', async ({
  page,
}) => {
  const problems = await watchProblems(page);
  const mock = await OperatorMock.install(page);
  await openPlans(page, 'en');
  await takeFirst(page, ORG_SELECT);
  await expect(page.locator('ops-assignment-change')).toBeVisible();
  await takeFirst(page, PLAN_SELECT);
  await page.locator(REVIEW).focus();
  await page.keyboard.press('Enter');
  const dialog = page.locator(CONSENT);
  await expect(dialog).toBeVisible();

  for (let press = 0; press < 4; press++) {
    await page.keyboard.press('Tab');
    expect(await dialog.evaluate((node) => node.contains(document.activeElement))).toBe(true);
  }
  await page.keyboard.press('Escape');

  await expect(dialog).toHaveCount(0);
  await expect(page.locator(REVIEW)).toBeFocused();
  expect(mock.calls.filter((call) => call.startsWith('PUT'))).toEqual([]);
  expect(problems).toEqual([]);
});

test('the top bar names the organization only while its data is on the screen', async ({
  page,
}) => {
  await OperatorMock.install(page);
  const badge = page.locator('header [data-support-access]');
  await openPlans(page, 'en');
  await expect(badge).toHaveCount(0);

  await openOrg(page, 'en');
  await expect(badge).toHaveText(
    'Support access: organization …0000000000a1 until 1/12/2030, 6:00:00 PM UTC',
  );
  await page.locator('nav a[href$="/settings"]').first().click();

  await expect(page).toHaveURL(/\/settings$/);
  await expect(badge).toHaveCount(0);
});

for (const state of PLAN_STATES) {
  const main = MAIN.includes(state.id);
  for (const size of main ? WIDTHS : WIDTHS.slice(0, 1)) {
    for (const theme of main ? THEMES : THEMES.slice(0, 1)) {
      test(`${state.id} at ${size.width}, ${theme}`, async ({ browser, baseURL }) => {
        const context = await browser.newContext({
          ...(baseURL === undefined ? {} : { baseURL }),
          viewport: size,
          colorScheme: theme,
        });
        const strings = { en: [] as string[], vi: [] as string[] };
        for (const locale of ['en', 'vi'] as const) {
          const { page, problems } = await render(context, state, locale);
          strings[locale] = withoutData(await screenStrings(page));
          await shoot(page, `${state.id}-${size.width}-${theme}-${locale}`);
          await expectSoundScreen(page, problems, `${state.id} ${locale} ${theme}`);
          await page.close();
        }
        expect(untranslated(strings.en, strings.vi), 'English left on the vi bundle').toEqual([]);
        await context.close();
      });
    }
  }

  for (const size of ZOOMS) {
    test(`${state.id} stays usable at ${size.zoom}`, async ({ browser, baseURL }) => {
      const context = await browser.newContext({
        ...(baseURL === undefined ? {} : { baseURL }),
        viewport: size,
      });
      for (const locale of ['en', 'vi'] as const) {
        const { page, problems } = await render(context, state, locale);
        expect(await sidewaysOverflow(page), `${locale}: sideways overflow`).toBeLessThanOrEqual(0);
        expect(await unreachable(page), `${locale}: unreachable`).toEqual([]);
        expect(problems).toEqual([]);
        await page.close();
      }
      await context.close();
    });
  }
}
