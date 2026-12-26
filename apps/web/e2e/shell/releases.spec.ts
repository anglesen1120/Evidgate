import { expect, test, type Locator, type Page } from '@playwright/test';

import { expectNoA11yViolations } from '../a11y/axe-scan';
import {
  LOCALES,
  localePath,
  ORG_ACME,
  PROJECT_STOREFRONT,
  seedStoredTheme,
  withVariants,
  type ShellLocale,
} from './support';
import { doubleTextSize } from './text-size.support';

/** The default G1 session grants no run code; this grant set holds `run:read`. */
const RUN_READ_GRANT = '?fixture.variant.listPermissions=settings-policy-readonly';
const WIDTHS = [1440, 900, 768, 390] as const;

function address(locale: ShellLocale, releaseId = '', ...variants: string[]): string {
  const suffix = releaseId === '' ? '' : `/${releaseId}`;
  return withVariants(
    localePath(
      locale,
      `/dev/releases/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/releases${suffix}`,
    ),
    [RUN_READ_GRANT, ...variants],
  );
}

const variant = (operation: string, name: string) => `?fixture.variant.${operation}=${name}`;

async function openRelease(page: Page, id: string, ...variants: string[]): Promise<Locator> {
  await page.goto(address('en', id, ...variants));
  const view = page.locator('app-release-view-page');
  await expect(view).toHaveAttribute('data-release-status', 'ready');
  await expect(view).not.toHaveAttribute('data-decision-status', /idle|loading/);
  return view;
}

async function openList(page: Page, ...variants: string[]): Promise<Locator> {
  await page.goto(address('en', '', ...variants));
  const list = page.locator('app-release-list-page');
  await expect(list).not.toHaveAttribute('data-list-status', /idle|loading/);
  return list;
}

const assessment = (page: Page) => page.locator('[data-summary="assessment"] [data-aggregate]');

/** How many lines the text of an element is drawn on. */
const textLines = (target: Locator) =>
  target.evaluate((element) => {
    const range = document.createRange();
    range.selectNodeContents(element);
    return new Set([...range.getClientRects()].map((rect) => Math.round(rect.top))).size;
  });

const pageOverflow = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);

async function tabTo(page: Page, target: Locator): Promise<void> {
  await expect(target).toBeVisible();
  for (let presses = 0; presses < 80; presses += 1) {
    if (await target.evaluate((element) => element === document.activeElement)) return;
    await page.keyboard.press('Tab');
  }
  await expect(target).toBeFocused();
}

test.describe('release list states', () => {
  test('shows the loading state, then the rows with their stored decisions', async ({ page }) => {
    await page.goto(address('en', '', '?fixture.latency=1500'));
    const list = page.locator('app-release-list-page');
    await expect(list).toHaveAttribute('data-list-status', 'loading');
    await expect(list).toHaveAttribute('data-list-status', 'ready');
    await expect(list.locator('[data-row-id="s805-pass"] [data-aggregate="PASS"]')).toBeVisible();
    await expect(
      list.locator('[data-row-id="s805-pending"] [data-aggregate="pending"]'),
    ).toBeVisible();
  });

  test('says the list is empty', async ({ page }) => {
    const list = await openList(page, variant('listReleases', 'empty'));
    await expect(list).toContainText('No releases yet');
  });

  test('words a withheld decision as no access, never as not evaluated', async ({ page }) => {
    const list = await openList(page, variant('listReleases', 'withheld'));
    await expect(list.locator('[data-decision-forbidden]')).toContainText('decision:read');
    await expect(list.locator('[data-aggregate="withheld"]').first()).toContainText('No access');
    await expect(list).not.toContainText(/not evaluated|no decision/i);
    await expect(list.locator('[data-aggregate="PASS"]')).toHaveCount(0);
  });

  test('names run:read when the list is refused', async ({ page }) => {
    const list = await openList(page, variant('listReleases', 'forbidden'));
    await expect(list.locator('[data-release-forbidden]')).toContainText('run:read');
    await expect(list.locator('app-data-table')).toHaveCount(0);
  });

  test('sends an expired session to sign in', async ({ page }) => {
    await page.goto(address('en', '', variant('listReleases', 'unauthorized')));
    await expect(page.getByText('Your session expired. Sign in again to continue.')).toBeVisible();
  });

  for (const [name, code] of [
    ['rate-limited', '429'],
    ['unavailable', '503'],
  ] as const) {
    test(`shows ${code} with its request id`, async ({ page }) => {
      const list = await openList(page, variant('listReleases', name));
      await expect(list).toContainText(code);
      await expect(list).toContainText('Request id');
    });
  }
});

test.describe('release view states', () => {
  test('shows the loading state before the record', async ({ page }) => {
    await page.goto(address('en', 's805-pass', '?fixture.latency=1500'));
    const view = page.locator('app-release-view-page');
    await expect(view).toHaveAttribute('data-release-status', 'loading');
    await expect(view).toHaveAttribute('data-release-status', 'ready');
  });

  test('a release without components is not a pass', async ({ page }) => {
    const view = await openRelease(page, 's805-none');
    await expect(view.locator('[data-release-empty]')).toContainText('not a pass');
    await expect(view).not.toContainText('Every component has a bound run');
    await expect(assessment(page)).toHaveAttribute('data-aggregate', 'pending');
  });

  test('a pending release claims no verdict', async ({ page }) => {
    const view = await openRelease(page, 's805-pending');
    await expect(assessment(page)).toHaveAttribute('data-aggregate', 'pending');
    await expect(view.locator('[data-summary="completeness"]')).toContainText('Not evaluated');
  });

  test('a partial release names what is missing', async ({ page }) => {
    const view = await openRelease(page, 's805-partial');
    await expect(view.locator('[data-notice="missing"]')).toContainText('2');
    await expect(view.locator('[data-row-id="api"] [data-component-status]')).toContainText(
      'Missing',
    );
  });

  for (const id of ['s805-missing-pass', 's805-missing-fail', 's805-missing-inconclusive']) {
    test(`${id}: a missing component never carries a passing chip`, async ({ page }) => {
      const view = await openRelease(page, id);
      await expect(view.locator('[data-notice="missing"]')).toBeVisible();
      await expect(assessment(page)).not.toHaveAttribute('data-aggregate', 'PASS');
      await expect(view.locator('[data-summary="assessment"]')).not.toContainText(/\bPASS\b/);
    });
  }

  test('a stored PASS the components do not back says why', async ({ page }) => {
    const view = await openRelease(page, 's805-missing-pass');
    await expect(assessment(page)).toHaveAttribute('data-aggregate', 'not-passing');
    await expect(view.locator('[data-notice="contradicted"]')).toContainText(
      'the evidence it needs is not all there',
    );
  });

  test('a manual-only PASS passes without calling any component missing', async ({ page }) => {
    const view = await openRelease(page, 's805-manual');
    await expect(assessment(page)).toHaveAttribute('data-aggregate', 'PASS');
    await expect(view.locator('[data-row-id="api"] [data-component-status]')).toHaveText(
      'Not part of this decision (manual evidence)',
    );
    await expect(view.locator('[data-notice="missing"], [data-notice="contradicted"]')).toHaveCount(
      0,
    );
    await expect(view.locator('[data-manual-evidence]')).toContainText('Counted');
  });

  test('offers no evidence context when it would be empty', async ({ page }) => {
    const view = await openRelease(page, 's805-pending');
    await expect(view.locator('[appPageHeaderActions]')).toHaveCount(0);
  });

  test('keeps focus on the filter after clearing it', async ({ page }) => {
    const view = await openRelease(page, 's805-pass');
    const filter = view.locator('#release-component-filter');
    await filter.fill('nothing-like-this');
    await view.getByRole('button', { name: 'Clear filter' }).press('Enter');
    await expect(filter).toBeFocused();
    await expect(view.locator('[data-row-id]')).toHaveCount(2);
  });

  // The releases the run corpus links to: run detail opens them.
  for (const id of ['091', '092']) {
    test(`release …${id} linked from run detail opens`, async ({ page }) => {
      const view = await openRelease(page, `018f0000-0000-7000-8000-000000000${id}`);
      await expect(assessment(page)).toHaveAttribute('data-aggregate', 'pending');
      await expect(view).not.toContainText('fixture_not_found');
    });
  }

  for (const [id, notice] of [
    ['s805-stale', 'mismatch'],
    ['s805-mixed', 'mixed'],
    ['s805-label', 'label-only'],
  ] as const) {
    test(`${id} states its ${notice} warning`, async ({ page }) => {
      const view = await openRelease(page, id);
      await expect(view.locator(`[data-notice="${notice}"]`)).toBeVisible();
      await expect(assessment(page)).not.toHaveAttribute('data-aggregate', 'PASS');
    });
  }

  test('a label-only component reads as label only, not as missing evidence', async ({ page }) => {
    const view = await openRelease(page, 's805-label');
    const row = view.locator('[data-row-id="mobile"]');
    await expect(row).toContainText('No build to match');
    await expect(row).toContainText('Label only');
    await expect(row).not.toContainText(/different build/i);
  });

  test('every bound run is listed and the counted one is marked', async ({ page }) => {
    const view = await openRelease(page, 's805-multirun');
    const web = view.locator('[data-row-id="web"]');
    await expect(web.locator('[data-bound-run]')).toHaveCount(3);
    await expect(web.locator('[data-counted]')).toHaveCount(1);
  });

  test('keeps the components and names decision:read when the decision is refused', async ({
    page,
  }) => {
    const view = await openRelease(page, 's805-pass', variant('getReleaseDecision', 'forbidden'));
    await expect(view.locator('[data-decision-forbidden]')).toContainText('decision:read');
    await expect(assessment(page)).toHaveAttribute('data-aggregate', 'withheld');
    await expect(view.locator('[data-row-id="web"] [data-bound-run]')).toHaveCount(1);
    await expect(view.locator('[data-aggregate="PASS"]')).toHaveCount(0);
    await expect(view).not.toContainText(/not evaluated|release:read/i);
  });

  test('names run:read when the release itself is refused', async ({ page }) => {
    await page.goto(address('en', 's805-pass', variant('getRelease', 'forbidden')));
    const view = page.locator('app-release-view-page');
    await expect(view.locator('[data-release-forbidden]')).toContainText('run:read');
    await expect(view.locator('app-release-binding-matrix')).toHaveCount(0);
  });

  test('sends an expired session to sign in', async ({ page }) => {
    await page.goto(address('en', 's805-pass', variant('getRelease', 'unauthorized')));
    await expect(page.getByText('Your session expired. Sign in again to continue.')).toBeVisible();
  });

  test('answers an unknown release as not found', async ({ page }) => {
    await page.goto(address('en', 's805-pass', variant('getRelease', 'not-found')));
    await expect(page.locator('app-release-view-page')).toContainText('Not found');
  });

  for (const [name, code] of [
    ['rate-limited', '429'],
    ['unavailable', '503'],
  ] as const) {
    for (const operation of ['getRelease', 'getReleaseDecision']) {
      test(`shows ${code} with its request id for ${operation}`, async ({ page }) => {
        await page.goto(address('en', 's805-pass', variant(operation, name)));
        const view = page.locator('app-release-view-page');
        await expect(view).toContainText(code);
        await expect(view).toContainText('Request id');
      });
    }
  }
});

test.describe('100 long-named components', () => {
  for (const locale of LOCALES) {
    for (const width of WIDTHS) {
      test(`${locale} ${width}px keeps the page from scrolling sideways, text 200% too`, async ({
        page,
      }) => {
        await page.setViewportSize({ width, height: 900 });
        await page.goto(address(locale, 's805-100-pass'));
        const matrix = page.locator('app-release-binding-matrix');
        await expect(matrix.locator('[data-row-id^="component-100-"]').first()).toBeAttached();
        expect(await pageOverflow(page)).toBeLessThanOrEqual(0);
        await doubleTextSize(page);
        await expect.poll(() => pageOverflow(page)).toBeLessThanOrEqual(0);
        const box = await matrix.boundingBox();
        expect(box === null ? Number.POSITIVE_INFINITY : box.x + box.width).toBeLessThanOrEqual(
          width,
        );
      });
    }
  }
});

test.describe('accessibility', () => {
  const screens = [
    ['list', '', []],
    ['partial release', 's805-partial', []],
    ['hidden decision', 's805-pass', [variant('getReleaseDecision', 'forbidden')]],
    ['label-only release', 's805-label', []],
    ['manual-only release', 's805-manual', []],
    ['evidence states release', 's805-states', []],
    ['open late window release', 's805-late-open', []],
  ] as const;

  for (const theme of ['light', 'dark'] as const) {
    for (const locale of LOCALES) {
      for (const [name, id, variants] of screens) {
        test(`${name} ${locale} ${theme} has no axe violation`, async ({ page }) => {
          await seedStoredTheme(page, theme);
          await page.goto(address(locale, id, ...variants));
          await expect(
            page.locator(id === '' ? '[data-row-id="s805-pass"]' : '[data-release-facts]').first(),
          ).toBeVisible();
          await expectNoA11yViolations(page, `${name} ${locale} ${theme}`);
        });
      }
    }
  }
});

test.describe('evidence freshness', () => {
  test('words every evidence state and never draws a PASS on old evidence unqualified', async ({
    page,
  }) => {
    const view = await openRelease(page, 's805-states');
    for (const [component, state] of [
      ['web', 'current'],
      ['api', 'newer_evidence'],
      ['worker', 'predates_build'],
      ['mobile', 'run_canceled'],
      ['search', 'not_evaluated'],
      ['billing', 'no_run'],
      ['ledger', 'not_evaluated'],
    ] as const) {
      await expect(
        view.locator(`[data-row-id="${component}"] [data-evidence-state="${state}"]`),
      ).toBeVisible();
    }
    for (const component of ['api', 'worker', 'search']) {
      const row = view.locator(`[data-row-id="${component}"]`);
      await expect(row.locator('[data-decision-qualified]')).toHaveText('Stored PASS');
      await expect(row.locator('[data-decision-note]')).toHaveText('Evidence not current');
      await expect(row.locator('app-decision-chip')).toHaveCount(0);
    }
    await expect(view.locator('[data-row-id="web"] app-decision-chip')).toBeVisible();
    await expect(view.locator('[data-notice="not-current"]')).toContainText(': 5.');
    await expect(view.locator('[data-summary="late-window"]')).toContainText('Open');
    await expect(view.locator('[data-summary="late-window"] time')).toHaveAttribute(
      'datetime',
      '2027-01-02T10:00:00Z',
    );
  });

  test('says no window is open and keeps a plain PASS on current evidence', async ({ page }) => {
    const view = await openRelease(page, 's805-pass');
    await expect(view.locator('[data-summary="late-window"]')).toContainText('None open');
    await expect(view.locator('[data-summary="freshness"]')).toContainText(/ago.*UTC/s);
    await expect(view.locator('[data-row-id] app-decision-chip')).toHaveCount(2);
    await expect(view.locator('[data-notice="not-current"]')).toHaveCount(0);
  });

  test('gives no age and no window for a release that is not evaluated', async ({ page }) => {
    const view = await openRelease(page, 's805-pending');
    await expect(view.locator('[data-summary="freshness"]')).toContainText('Not evaluated');
    await expect(view.locator('[data-summary="late-window"]')).toContainText('Not evaluated');
  });

  // A clipped last column would hide the qualification of the stored decision.
  for (const [width, records] of [
    [1440, 0],
    [1280, 1],
  ] as const) {
    test(`${width}px: the matrix is never clipped`, async ({ page }) => {
      await page.setViewportSize({ width, height: 900 });
      const view = await openRelease(page, 's805-states');
      await expect(view.locator('app-data-table-records')).toHaveCount(records);
      await expect
        .poll(() =>
          view
            .locator('app-data-table .scroll')
            .evaluate((scroller) => scroller.scrollWidth - scroller.clientWidth),
        )
        .toBeLessThanOrEqual(0);
    });
  }

  for (const locale of LOCALES) {
    test(`${locale} 1440px: the matrix breaks no reason code and no column name`, async ({
      page,
    }) => {
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.goto(address(locale, 's805-states'));
      const view = page.locator('app-release-view-page');
      await expect(view).toHaveAttribute('data-decision-status', 'ready');
      await expect(view.locator('app-data-table-records')).toHaveCount(0);
      for (const code of await view.locator('[data-component-reason] code').all()) {
        expect(await textLines(code)).toBe(1);
      }
      // Vietnamese column names hold spaces and may wrap between words.
      if (locale === 'en') {
        const component = view.getByRole('columnheader', { name: 'Component', exact: true });
        expect(await textLines(component)).toBe(1);
      }
    });
  }

  for (const width of WIDTHS) {
    test(`${width}px: the states release never scrolls sideways, text 200% too`, async ({
      page,
    }) => {
      await page.setViewportSize({ width, height: 900 });
      await openRelease(page, 's805-states');
      expect(await pageOverflow(page)).toBeLessThanOrEqual(0);
      await doubleTextSize(page);
      await expect.poll(() => pageOverflow(page)).toBeLessThanOrEqual(0);
    });
  }

  test('the keyboard reaches each flagged run link and the shared policy hash', async ({
    page,
  }) => {
    const view = await openRelease(page, 's805-states');
    for (const component of ['api', 'worker', 'mobile', 'search', 'ledger']) {
      await tabTo(page, view.locator(`article[data-component="${component}"] a`));
    }
    for (const button of await view.locator('[data-policy-hash]').getByRole('button').all()) {
      await tabTo(page, button);
    }
  });

  test('the keyboard reaches each differing policy hash', async ({ page }) => {
    const view = await openRelease(page, 's805-mixed');
    const hashes = view.locator('[data-policy-hash] li');
    await expect(hashes).toHaveCount(2);
    for (const hash of [hashes.first(), hashes.last()]) {
      for (const button of await hash.getByRole('button').all()) await tabTo(page, button);
    }
  });
});

test.describe('keyboard only', () => {
  for (const locale of LOCALES) {
    test(`${locale}: list to release to bound run and back keeps focus`, async ({ page }) => {
      await page.goto(address(locale));
      const releaseLink = page.locator('[data-row-id="s805-pass"] a');
      await tabTo(page, releaseLink);
      await page.keyboard.press('Enter');

      const runLink = page.locator('[data-row-id="web"] [data-bound-run] a');
      await expect(runLink).toHaveAttribute('href', /\?evidence_revision=3$/);
      await tabTo(page, runLink);
      await page.keyboard.press('Enter');
      const run = page.locator('app-run-detail-page');
      await expect(run).toBeVisible();
      await expect(page).toHaveURL(/evidence_revision=3/);
      await expect(run).not.toContainText(/fixture_not_found|Request id/);

      await page.goBack();
      await expect(runLink).toBeFocused();
      await page.goBack();
      await expect(releaseLink).toBeFocused();

      await page.keyboard.press('Enter');
      const back = page.locator('[data-release-back]');
      await tabTo(page, back);
      await page.keyboard.press('Enter');
      await expect(releaseLink).toBeFocused();
    });

    test(`${locale}: Back from a release on page 2 returns to page 2 and its row`, async ({
      page,
    }) => {
      await page.goto(address(locale, '', variant('listReleases', 'two-pages')));
      const next = page.locator('button[data-page="next"]');
      await tabTo(page, next);
      await page.keyboard.press('Enter');
      const releaseLink = page.locator('[data-row-id="s805-pending"] a');
      await tabTo(page, releaseLink);
      await page.keyboard.press('Enter');
      await expect(page.locator('app-release-view-page')).toHaveAttribute(
        'data-release-status',
        'ready',
      );

      await page.goBack();
      await expect(releaseLink).toBeFocused();
      await expect(page.locator('[data-row-id="s805-pass"]')).toHaveCount(0);
    });
  }
});
