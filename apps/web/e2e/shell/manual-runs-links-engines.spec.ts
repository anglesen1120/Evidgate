// The requirement Links case table reads as record cards in two engines.
import { existsSync } from 'node:fs';
import { expect, test, webkit } from '@playwright/test';
import { fixturesBaseUrl, localePath } from './support';
import { PROJECT_PATH, REQUIREMENT_WITH_CASES, shot } from './manual-runs-matrix.support';

for (const engine of ['chromium', 'webkit'] as const) {
  test(`requirement Links cases read as record cards at 1440 in ${engine}`, async ({
    browser,
  }, testInfo) => {
    const installed = `${process.env['HOME'] ?? ''}/Library/Caches/ms-playwright/webkit-2388/pw_run.sh`;
    const executablePath = [installed, webkit.executablePath()].find((path) => existsSync(path));
    test.skip(
      engine === 'webkit' && executablePath === undefined,
      'WebKit is not installed: run `npx playwright install webkit`',
    );
    const owned =
      engine === 'webkit'
        ? // The project's `channel: chrome` would otherwise be inherited, which WebKit rejects.
          await webkit.launch({ channel: undefined, executablePath })
        : undefined;
    const context = await (owned ?? browser).newContext({
      baseURL: fixturesBaseUrl(),
      viewport: { width: 1440, height: 900 },
      bypassCSP: true,
    });
    try {
      const page = await context.newPage();
      await page.goto(
        localePath(
          'en',
          `${PROJECT_PATH}/authoring/requirements/${REQUIREMENT_WITH_CASES}?panel=links`,
        ),
      );
      const table = page.locator('app-requirement-links app-data-table').nth(1);
      await expect(table).toBeVisible();
      // Seven columns do not fit the 800px pane, so both engines reflow to one card per case.
      await expect(table.locator('.eg-table-record').first()).toBeVisible();
      await expect(table.getByRole('columnheader')).toHaveCount(0);
      const measured = await table.evaluate((root) => ({
        pane: Math.round(root.getBoundingClientRect().width),
        facts: [...(root.querySelector('.eg-table-record')?.querySelectorAll('dt') ?? [])].map(
          (term) => (term.textContent ?? '').trim(),
        ),
        caseText: [...root.querySelectorAll('.links-case-text')].map((text) =>
          Math.round(text.getBoundingClientRect().width),
        ),
        scroll: root.scrollWidth - root.clientWidth,
      }));
      await testInfo.attach(`links-cards-${engine}`, {
        body: JSON.stringify(measured, null, 2),
        contentType: 'application/json',
      });
      await shot(page, `links-case-table-1440-${engine}`);
      expect(measured.facts.slice(0, 2), `${engine}: the title follows the code`).toEqual([
        'Code',
        'Title',
      ]);
      expect(measured.caseText.length).toBeGreaterThan(0);
      for (const width of measured.caseText) {
        expect(width, `${engine}: a text fact keeps its 12rem floor`).toBeGreaterThanOrEqual(190);
      }
      expect(measured.scroll, `${engine}: the cards fit their pane at 1440`).toBeLessThanOrEqual(0);
    } finally {
      await context.close();
      await owned?.close();
    }
  });
}
