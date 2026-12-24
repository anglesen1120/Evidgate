// Step 4 in the real browser: every state in both bundles, both themes and three widths, with axe,
// heading order and focus, plus the interactions jsdom cannot prove (paging 201 cases, download).

import { expect, test, type Download, type Page } from '@playwright/test';

import { REPORT_DOWNLOAD_URL } from '../../src/app/core/dev-fixtures/fixture-onboarding-report';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { expectNoHorizontalScroll } from './onboarding-sample-run-support';
import {
  backButton,
  CREATED_PROJECT,
  expectCurrentStep,
  onboardingPath,
  seedQueryWith,
  type OnboardingSeed,
} from './onboarding-support';
import {
  currentTheme,
  LOCALES,
  seedStoredTheme,
  THEMES,
  withVariant,
  type ShellLocale,
} from './support';

const SHOTS = process.env['EVIDGATE_SHOTS'] ?? '/tmp/s775-ui';
const WIDTHS = [1440, 768, 390] as const;

const list = (variant: string) => `fixture.variant.listRunReports=${variant}`;
const detail = (variant: string) => `fixture.variant.getReportComparison=${variant}`;
const GRANTED = 'fixture.variant.listPermissions=onboarding-artifacts';

interface State {
  readonly name: string;
  readonly seed: OnboardingSeed;
  readonly extra: readonly string[];
  /** Visible once the state has settled. */
  readonly ready: string;
  /** How the step is reached from where the wizard opens. */
  readonly open?: 'back' | 'select';
}

const RUN = 'onboarding-run-complete';
const STATES: readonly State[] = [
  {
    name: 'no-run',
    seed: 'onboarding-project',
    extra: [],
    ready: 'onboarding-compare-empty',
    open: 'select',
  },
  { name: 'waiting', seed: RUN, extra: [list('empty')], ready: 'onboarding-compare-checking' },
  {
    name: 'no-report',
    seed: 'onboarding-evidence',
    extra: [list('empty')],
    ready: 'onboarding-compare-empty',
    open: 'back',
  },
  { name: 'match', seed: RUN, extra: [GRANTED], ready: 'onboarding-compare-verdict' },
  { name: 'partial', seed: RUN, extra: [detail('partial')], ready: 'onboarding-compare-verdict' },
  {
    name: 'malformed',
    seed: RUN,
    extra: [detail('malformed')],
    ready: 'onboarding-compare-reason',
  },
  {
    name: 'unsupported',
    seed: RUN,
    extra: [detail('unsupported')],
    ready: 'onboarding-compare-reason',
  },
  {
    name: 'hostile',
    seed: RUN,
    extra: [list('hostile'), detail('hostile')],
    ready: 'onboarding-compare-cases',
  },
  { name: 'forbidden', seed: RUN, extra: [list('forbidden')], ready: 'onboarding-compare-failure' },
  { name: 'not-found', seed: RUN, extra: [list('not-found')], ready: 'onboarding-compare-failure' },
  {
    name: 'rate-limited',
    seed: RUN,
    extra: [list('rate-limited')],
    ready: 'onboarding-compare-failure',
  },
  {
    name: 'unavailable',
    seed: RUN,
    extra: [list('unavailable')],
    ready: 'onboarding-compare-failure',
  },
];

function url(locale: ShellLocale, seed: OnboardingSeed, extra: readonly string[]): string {
  return withVariant(onboardingPath(locale, CREATED_PROJECT), seedQueryWith(seed, extra));
}

async function openState(page: Page, locale: ShellLocale, state: State): Promise<void> {
  await page.goto(url(locale, state.seed, state.extra));
  if (state.open === 'back') {
    await expectCurrentStep(page, 5);
    await backButton(page).click();
  } else if (state.open === 'select') {
    await expectCurrentStep(page, 3);
    await page.getByTestId('onboarding-select-step-4').click();
  }
  await expect(page.getByTestId('onboarding-report-compare')).toBeVisible();
  await expect(page.getByTestId(state.ready)).toBeVisible();
}

/** Headings never skip a level on the way down. */
async function expectHeadingOrder(page: Page): Promise<void> {
  const levels = await page
    .locator('main')
    .locator('h1, h2, h3, h4, h5, h6')
    .evaluateAll((headings) => headings.map((heading) => Number(heading.tagName.slice(1))));
  levels.forEach((level, index) => {
    expect(level, `heading levels ${levels.join(',')}`).toBeLessThanOrEqual(
      (levels[index - 1] ?? 0) + 1,
    );
  });
}

test.describe('step 4 states', () => {
  for (const state of STATES) {
    for (const locale of LOCALES) {
      for (const theme of THEMES) {
        test(`${state.name}, ${locale}, ${theme}`, async ({ page }) => {
          await seedStoredTheme(page, theme);
          await openState(page, locale, state);
          expect(await currentTheme(page)).toBe(theme);
          await expect(page.locator('html')).toHaveAttribute('lang', locale);
          if (state.open !== undefined) {
            await expect(page.locator('#onboarding-step-title')).toBeFocused();
          }
          await expectHeadingOrder(page);

          for (const width of WIDTHS) {
            await page.setViewportSize({ width, height: 900 });
            await expectNoHorizontalScroll(page);
            await expectNoA11yViolations(page, `step 4 ${state.name} ${locale}/${theme}/${width}`);
            await page.screenshot({
              path: `${SHOTS}/${state.name}-${locale}-${theme}-${width}.png`,
              fullPage: true,
            });
          }
        });
      }
    }
  }
});

test.describe('step 4 behaviour', () => {
  test('states every code with its count in Vietnamese, and an unknown code as its word', async ({
    page,
  }) => {
    await page.goto(url('vi', RUN, [detail('partial')]));
    const differences = page.getByTestId('onboarding-compare-differences');
    await expect(differences.locator('li[data-code]')).toHaveCount(6);
    for (const [code, count, words] of [
      ['count_mismatch', 1, 'Số kiểm thử báo cáo nêu khác'],
      ['status_mismatch', 2, 'thất bại, lỗi hoặc bỏ qua'],
      ['unmapped_case', 3, 'không lập kế hoạch'],
      ['duplicate_case', 4, 'cùng một lần thực thi'],
      ['identity_dropped', 5, 'không thể ánh xạ'],
      ['later_code', 6, 'không biết mã này'],
    ] as const) {
      const row = differences.locator(`li[data-code="${code}"]`);
      await expect(row).toContainText(`Số lượng: ${count}`);
      await expect(row).toContainText(words);
    }
    // The catalog is not an open entry in this build: words only, no link.
    await expect(page.getByTestId('onboarding-compare-mappings')).toHaveCount(0);
    await expect(page.getByTestId('onboarding-compare-open-run')).toHaveCount(0);
  });

  test('pages 201 cases without duplicates and keeps focus at the list', async ({ page }) => {
    await page.goto(url('en', RUN, [detail('large')]));
    const more = page.getByTestId('onboarding-compare-more-cases');
    await more.focus();
    await page.keyboard.press('Enter');
    await expect(more).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(more).toHaveCount(0);
    await expect(page.locator('#onboarding-compare-cases-title')).toBeFocused();
    const cases = page.getByTestId('onboarding-compare-cases');
    await expect(cases.locator('[role="table"]')).toHaveAttribute('aria-rowcount', '202');
  });

  test('shows markup and bidirectional controls as text', async ({ page }) => {
    await page.goto(url('en', RUN, [list('hostile'), detail('hostile')]));
    const cases = page.getByTestId('onboarding-compare-cases');
    await expect(cases).toContainText('<img src=x onerror=alert(1)> ⟨U+202E⟩elif.exe');
    await expect(cases).toContainText('<script>alert(1)</script>');
    await expect(cases.locator('img, script')).toHaveCount(0);
    await expect(page.getByTestId('onboarding-compare-report-facts')).toContainText(
      '<b>junit</b>⟨U+202E⟩',
    );
  });

  test('switches reports and loads older ones', async ({ page }) => {
    await page.goto(url('en', RUN, [list('many')]));
    await page.getByTestId('onboarding-compare-more-reports').click();
    await expect(page.getByTestId('onboarding-compare-more-reports')).toHaveCount(0);
    await page.locator('#onboarding-compare-report').click();
    await expect(page.getByRole('option')).toHaveCount(2);
    await page.getByRole('option').nth(1).click();
    await expect(page.getByTestId('onboarding-compare-reports')).toContainText(
      'read again after it first arrived',
    );
  });

  test('disables the raw report without artifact:read and says why', async ({ page }) => {
    await page.goto(url('en', RUN, []));
    const download = page.getByTestId('onboarding-compare-download');
    await expect(download).toHaveAttribute('aria-disabled', 'true');
    await expect(download).toBeDisabled();
    await expect(page.getByTestId('onboarding-compare-download-reason')).toContainText(
      'artifact:read',
    );
    await download.screenshot({ path: `${SHOTS}/download-disabled.png` });
  });

  test('shows the server reason when the gate refuses the download', async ({ page }) => {
    await page.goto(
      url('en', RUN, [GRANTED, 'fixture.variant.getArtifactDownloadUrl=sensitivity-forbidden']),
    );
    await page.getByTestId('onboarding-compare-download').click();
    await expect(page.getByTestId('onboarding-compare-download-server')).toContainText(
      'higher sensitivity clearance',
    );
    await page
      .getByTestId('onboarding-report-compare')
      .screenshot({ path: `${SHOTS}/download-refused.png` });
  });

  test('returns to step 4 on reload while the run has no evidence', async ({ page }) => {
    await page.goto(url('en', RUN, []));
    await expectCurrentStep(page, 4);
    await expect(page.getByTestId('onboarding-compare-verdict')).toBeVisible();
    const stored = await page.evaluate(() => localStorage.length + sessionStorage.length);
    await page.reload();
    await expectCurrentStep(page, 4);
    await expect(page.getByTestId('onboarding-compare-verdict')).toBeVisible();
    expect(await page.evaluate(() => localStorage.length + sessionStorage.length)).toBe(stored);
  });
});

// The rest of this suite bypasses CSP for axe. Here the committed app-origin policy, which the
// static server sends on every response, is enforced while the browser leaves for storage.
test.describe('step 4 raw report under the enforced policy', () => {
  test.use({ bypassCSP: false });

  test('starts an attachment download from another origin and stays on the step', async ({
    page,
  }) => {
    const refusals: string[] = [];
    page.on('console', (message) => {
      if (/content security policy|trusted ?types/i.test(message.text())) {
        refusals.push(message.text());
      }
    });
    await page.addInitScript(() => {
      document.addEventListener(
        'securitypolicyviolation',
        (event) => {
          document.documentElement.dataset['cspRefused'] = event.effectiveDirective;
        },
        true,
      );
    });
    const referrers: (string | undefined)[] = [];
    await page.context().route(REPORT_DOWNLOAD_URL, (route) => {
      referrers.push(route.request().headers()['referer']);
      return route.fulfill({
        body: '<testsuite name="secret-marker"/>',
        contentType: 'application/xml',
        headers: { 'content-disposition': 'attachment; filename="sample-report.xml"' },
      });
    });
    // With no opener the download belongs to the new tab; which page reports it is the browser's.
    const saved = new Promise<Download>((resolve) => {
      page.on('download', resolve);
      page.context().on('page', (tab) => tab.on('download', resolve));
    });

    const response = await page.goto(url('en', RUN, [GRANTED]));
    expect(response?.headers()['content-security-policy']).toContain("connect-src 'self'");
    await expect(page.getByTestId('onboarding-compare-verdict')).toBeVisible();
    const address = page.url();
    await page.getByTestId('onboarding-compare-download').click();

    expect((await saved).suggestedFilename()).toBe('sample-report.xml');
    await expect(page.getByTestId('onboarding-compare-reports')).toContainText('Download started.');
    expect(page.url()).toBe(address);
    expect(referrers).toEqual([undefined]);
    await expect(page.locator('a[href^="https://storage.fixture.test"]')).toHaveCount(0);
    await expect(page.locator('body')).not.toContainText('secret-marker');
    expect(await page.locator('html').getAttribute('data-csp-refused')).toBeNull();
    expect(refusals).toEqual([]);
  });
});
