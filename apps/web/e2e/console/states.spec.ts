// Every state at both widths, both themes and both bundles, then at the 200% and 400% zoom
// equivalents of a 1440x900 window.
import { expect, test, type BrowserContext, type Page } from '@playwright/test';

import { AI_STATES } from './ai-states';
import {
  expectSoundScreen,
  screenStrings,
  sidewaysOverflow,
  unreachable,
  untranslated,
  watchProblems,
} from './checks';
import { OperatorMock } from './operator-mock';
import { SIGN_IN_STATES } from './sign-in-states';
import { STATES, type Locale, type State } from './states';

const WIDTHS = [
  { width: 1440, height: 900 },
  { width: 390, height: 844 },
];
const ZOOMS = [
  { zoom: '200%', width: 720, height: 450 },
  { zoom: '400%', width: 360, height: 225 },
];
const THEMES = ['light', 'dark'] as const;

async function render(context: BrowserContext, state: State, locale: Locale) {
  const page: Page = await context.newPage();
  const problems = await watchProblems(page);
  const mock = await OperatorMock.install(page);
  await state.drive(page, mock, locale);
  await expect(page.locator('html')).toHaveAttribute('lang', locale);
  return { page, problems };
}

for (const state of [...STATES, ...SIGN_IN_STATES, ...AI_STATES]) {
  for (const size of WIDTHS) {
    for (const theme of THEMES) {
      test(`${state.id} at ${size.width}, ${theme}`, async ({ browser, baseURL }) => {
        const context = await browser.newContext({
          ...(baseURL === undefined ? {} : { baseURL }),
          viewport: size,
          colorScheme: theme,
        });
        const strings = { en: [] as string[], vi: [] as string[] };
        for (const locale of ['en', 'vi'] as const) {
          const { page, problems } = await render(context, state, locale);
          strings[locale] = await screenStrings(page);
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
