import { readFile } from 'node:fs/promises';
import { expect, test, type Locator, type Page } from '@playwright/test';
import { expectNoA11yViolations } from '../a11y/axe-scan';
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
  withVariant,
} from './support';
import { AUTHORING_XLSX_BASE64 } from '../../src/app/core/dev-fixtures/fixture-catalog-authoring-impex-rows';

declare global {
  interface Window {
    authoringDownloadUrls?: { created: string[]; revoked: string[] };
  }
}

const COLUMNS =
  'kind,key,parent_key,item_key,node_kind,title,description,precondition,steps,priority,state,code,position';
const CSV = COLUMNS + '\nnode,n1,,,module,Checkout,,,,,,,0\n';
const base = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}/authoring/import-export`;
async function calls(page: Page, operation: 'import' | 'export'): Promise<FixtureCallRecord[]> {
  return page.evaluate(
    ({ key, suffix }) =>
      (window[key] ?? []).filter((request) =>
        new URL(request.url, location.origin).pathname.endsWith(suffix),
      ),
    { key: FIXTURE_REQUEST_LOG, suffix: '/authoring/' + operation },
  );
}
async function keyboardTo(page: Page, target: Locator): Promise<void> {
  for (let step = 0; step < 140; step++) {
    if (await target.evaluate((element) => element === document.activeElement)) return;
    await page.keyboard.press('Tab');
  }
  await expect(target).toBeFocused();
}
async function pick(page: Page): Promise<void> {
  await page
    .locator('[data-import-file]')
    .setInputFiles({ name: 'authoring.csv', mimeType: 'text/csv', buffer: Buffer.from(CSV) });
}
async function selectJson(page: Page): Promise<void> {
  await page.locator('#authoring-export-format').click();
  await page.getByRole('option', { name: 'JSON', exact: true }).click();
  await expect(page.getByRole('listbox')).toHaveCount(0);
}

for (const locale of LOCALES) {
  for (const theme of THEMES) {
    for (const width of [360, 1280]) {
      test(`import is confirm-only and export stays accessible (${locale}, ${theme}, ${width})`, async ({
        page,
      }) => {
        await page.setViewportSize({ width, height: 900 });
        await seedStoredTheme(page, theme);
        await page.goto(localePath(locale, base));
        await expect(page.locator('main h1')).toHaveCount(1);
        expect(await calls(page, 'import')).toEqual([]);
        if (width === 360) {
          await expect(page.locator('[data-import-file]')).toHaveCount(0);
          await expect(page.locator('[data-import-confirm]')).toHaveCount(0);
        } else {
          await expect(page.locator('[data-import-confirm]')).toHaveCount(0);
          await pick(page);
          await expect(page.locator('app-import-preview')).toContainText('Checkout');
          const pager = page.locator('app-import-preview app-data-table-pager');
          await expect(
            pager.getByText(locale === 'vi' ? 'Hiển thị 1–1 trên 1' : 'Showing 1–1 of 1', {
              exact: true,
            }),
          ).toBeVisible();
          await expect(pager.getByRole('navigation')).toHaveCount(0);
          await expect(pager.locator('button, [role="combobox"]')).toHaveCount(0);
          await expect(page.locator('[data-import-history] app-data-table-pager')).toHaveCount(1);
          await expect(page.locator('[data-import-history]')).toContainText(
            locale === 'vi' ? 'mới nhất trước' : 'newest first',
          );
          expect(await calls(page, 'import')).toEqual([]);
          await keyboardTo(page, page.locator('[data-import-preview]'));
          await page.keyboard.press('Enter');
          await expect(page.locator('[data-import-confirm]')).toBeEnabled();
          const preview = (await calls(page, 'import'))[0];
          expect(new URL(preview!.url, 'https://example.test').searchParams.get('dry_run')).toBe(
            'true',
          );
          await page.locator('[data-import-confirm]').click();
          await expect(page.locator('[data-import-success]')).toBeVisible();
          const imported = await calls(page, 'import');
          expect(imported).toHaveLength(2);
          expect(
            new URL(imported[1]!.url, 'https://example.test').searchParams.get('dry_run'),
          ).toBe('false');
          expect(imported[1]!.headers['idempotency-key']).not.toEqual(
            imported[0]!.headers['idempotency-key'],
          );
          await expect(page.locator('[data-import-success]')).toContainText(
            '018f0000-0000-7000-8000-00000000af02',
          );
        }
        await expectNoA11yViolations(page, `authoring import ${locale} ${theme} ${width}`);
        await page.locator('[data-impex-export-tab]').click();
        await expect(page.locator('[data-export-selected]')).toBeDisabled();
        await expect(page.locator('[data-export-filtered]')).toBeDisabled();
        await selectJson(page);
        const opener = page.locator('[data-export-download]');
        await keyboardTo(page, opener);
        await page.keyboard.press('Enter');
        await expect(page.locator('[data-export-cancel]')).toBeFocused();
        await expect(page.getByRole('dialog')).toContainText('Storefront');
        expect(await calls(page, 'export')).toEqual([]);
        await page.keyboard.press('Escape');
        await expect(page.getByRole('dialog')).toHaveCount(0);
        await expect(opener).toBeFocused();
        await opener.click();
        await expect(page.locator('[data-export-cancel]')).toBeFocused();
        const downloaded = page.waitForEvent('download');
        await page.locator('[data-export-confirm]').click();
        expect((await downloaded).suggestedFilename()).toBe('authoring-export.json');
        const exported = await calls(page, 'export');
        expect(exported).toHaveLength(1);
        const params = new URL(exported[0]!.url, 'https://example.test').searchParams;
        expect(Object.fromEntries(params)).toEqual({
          format: 'json',
          include: 'nodes,items,cases',
        });
        expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(
          true,
        );
        await expectNoA11yViolations(page, `authoring import/export ${locale} ${theme} ${width}`);
      });
    }
  }

  for (const [variant, reason] of [
    ['mixed', 'invalid_text'],
    ['duplicate', 'duplicate_key'],
    ['prefix', 'code_conflict'],
    ['file', 'unsupported_format'],
    ['header', 'unsupported_format'],
    ['format', 'unsupported_format'],
  ] as const) {
    test(`import ${variant} refusal focuses its summary and never writes (${locale})`, async ({
      page,
    }) => {
      await page.setViewportSize({ width: 1280, height: 900 });
      await page.goto(
        withVariant(localePath(locale, base), `fixture.variant.importAuthoring=${variant}`),
      );
      await pick(page);
      await page.locator('[data-import-preview]').click();
      const summary = page.locator('#authoring-import-errors');
      await expect(summary).toBeVisible();
      await expect(summary).toBeFocused();
      await expect(summary).toContainText(reason);
      await expect(page.locator('[data-import-confirm]')).toBeDisabled();
      await expect(page.locator('[data-import-success]')).toHaveCount(0);
      const first = summary.getByRole('link').first();
      const id = (await first.getAttribute('href'))!;
      await first.click();
      await expect(page.locator(id)).toBeFocused();
      const requests = await calls(page, 'import');
      expect(requests).toHaveLength(1);
      expect(new URL(requests[0]!.url, 'https://example.test').searchParams.get('dry_run')).toBe(
        'true',
      );
      await expectNoA11yViolations(page, `authoring import ${variant} ${locale}`);
    });
  }

  test(`read-only permission refuses import without hiding export (${locale})`, async ({
    page,
  }) => {
    await page.goto(
      withVariant(localePath(locale, base), 'fixture.variant.listPermissions=limited'),
    );
    await expect(page.locator('[data-import-file]')).toHaveCount(0);
    await page.locator('[data-impex-export-tab]').click();
    await expect(page.locator('[data-export-download]')).toBeEnabled();
    expect(await calls(page, 'import')).toEqual([]);
  });

  test(`empty node and unavailable selection scopes never broaden to a project export (${locale})`, async ({
    page,
  }) => {
    await page.goto(localePath(locale, base + '?ids=selected-case'));
    await page.locator('[data-impex-export-tab]').click();
    await expect(page.locator('[data-export-unavailable]')).toBeVisible();
    await expect(page.locator('[data-export-download]')).toBeDisabled();
    expect(await calls(page, 'export')).toEqual([]);
  });

  test(`unchanged import is an honest no-op with no fabricated batch (${locale})`, async ({
    page,
  }) => {
    await page.goto(withVariant(localePath(locale, base), 'fixture.variant.importAuthoring=noop'));
    await pick(page);
    await page.locator('[data-import-preview]').click();
    await expect(page.locator('[data-import-confirm]')).toBeEnabled();
    await page.locator('[data-import-confirm]').click();
    await expect(page.locator('[data-import-success]')).toContainText(
      locale === 'vi' ? 'Không có gì để nhập' : 'Nothing to import',
    );
    await expect(page.locator('[data-import-success] app-copyable-identifier')).toHaveCount(0);
  });

  test(`export 413 explains the scope refusal without downloading a truncated file (${locale})`, async ({
    page,
  }) => {
    await page.goto(
      withVariant(localePath(locale, base), 'fixture.variant.exportAuthoring=too-large'),
    );
    await page.locator('[data-impex-export-tab]').click();
    await page.locator('[data-export-download]').click();
    await page.locator('[data-export-confirm]').click();
    await expect(page.locator('app-authoring-export-panel app-request-state')).toContainText(
      locale === 'vi' ? 'nhỏ hơn' : 'smaller node scope',
    );
    await expect(page.getByRole('dialog')).toHaveCount(0);
  });

  for (const theme of THEMES) {
    for (const width of [360, 1280]) {
      test(`XLSX export downloads workbook bytes and revokes its object URL (${locale}, ${theme}, ${width})`, async ({
        page,
      }) => {
        await page.setViewportSize({ width, height: 900 });
        await seedStoredTheme(page, theme);
        await page.addInitScript(() => {
          const log = { created: [] as string[], revoked: [] as string[] };
          window.authoringDownloadUrls = log;
          const create = URL.createObjectURL.bind(URL);
          const revoke = URL.revokeObjectURL.bind(URL);
          URL.createObjectURL = (blob) => {
            const url = create(blob);
            log.created.push(url);
            return url;
          };
          URL.revokeObjectURL = (url) => {
            log.revoked.push(url);
            revoke(url);
          };
        });
        const violations: string[] = [];
        page.on('console', (message) => {
          if (/content security policy|violates.*policy/i.test(message.text()))
            violations.push(message.text());
        });
        await page.goto(localePath(locale, base));
        await page.clock.install();
        await page.locator('[data-impex-export-tab]').click();
        await page.locator('#authoring-export-format').click();
        await page.getByRole('option', { name: 'XLSX', exact: true }).click();
        await keyboardTo(page, page.locator('[data-export-download]'));
        await page.keyboard.press('Enter');
        await expect(page.locator('[data-export-cancel]')).toBeFocused();
        const downloaded = page.waitForEvent('download', { timeout: 10_000 });
        await page.locator('[data-export-confirm]').click();
        const workbook = await downloaded.catch((cause: unknown) => {
          throw new Error(`XLSX download failed. CSP console: ${violations.join('\\n')}`, {
            cause,
          });
        });
        expect(workbook.suggestedFilename()).toBe('authoring-export.xlsx');
        const path = await workbook.path();
        if (!path) throw new Error('Downloaded workbook has no saved path');
        expect((await readFile(path)).subarray(0, 2)).toEqual(Buffer.from([0x50, 0x4b]));
        expect(violations).toEqual([]);
        await page.clock.fastForward(30_000);
        const urls = await page.evaluate(() => window.authoringDownloadUrls);
        expect(urls?.created).toHaveLength(1);
        expect(urls?.revoked).toEqual(urls?.created);
        const request = (await calls(page, 'export'))[0];
        if (!request) throw new Error('Expected an XLSX export request');
        expect(
          Object.fromEntries(new URL(request.url, 'https://example.test').searchParams),
        ).toEqual({
          format: 'xlsx',
          include: 'nodes,items,cases',
        });
        await expectNoA11yViolations(page, `XLSX export ${locale} ${theme} ${width}`);
      });
    }

    test(`XLSX import previews the server report before explicit confirmation (${locale}, ${theme})`, async ({
      page,
    }) => {
      await page.setViewportSize({ width: 1280, height: 900 });
      await seedStoredTheme(page, theme);
      await page.goto(localePath(locale, base));
      await page.locator('[data-import-file]').setInputFiles({
        name: 'authoring.xlsx',
        mimeType: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
        buffer: Buffer.from(AUTHORING_XLSX_BASE64, 'base64'),
      });
      await expect(page.locator('#authoring-import-format')).toContainText('XLSX');
      expect(await calls(page, 'import')).toEqual([]);
      await keyboardTo(page, page.locator('[data-import-preview]'));
      await page.keyboard.press('Enter');
      await expect(page.locator('[data-import-confirm]')).toBeEnabled();
      await expect(page.locator('app-import-preview')).toContainText('n1');
      await expect(page.locator('app-import-preview')).not.toContainText('Checkout');
      await page.locator('[data-import-confirm]').click();
      await expect(page.locator('[data-import-success]')).toBeVisible();
      const imported = await calls(page, 'import');
      expect(imported).toHaveLength(2);
      expect(
        imported.map((request) =>
          Object.fromEntries(new URL(request.url, 'https://example.test').searchParams),
        ),
      ).toEqual([
        { format: 'xlsx', dry_run: 'true' },
        { format: 'xlsx', dry_run: 'false' },
      ]);
      const [preview, confirmed] = imported;
      if (!preview || !confirmed) throw new Error('Expected dry-run and confirmation requests');
      expect(preview.headers['idempotency-key']).not.toEqual(confirmed.headers['idempotency-key']);
      await expectNoA11yViolations(page, `XLSX import ${locale} ${theme}`);
    });
  }
}

async function noSidewaysScroll(page: Page): Promise<void> {
  await expect
    .poll(() => page.evaluate(() => document.documentElement.scrollWidth - innerWidth))
    .toBeLessThanOrEqual(0);
}

for (const locale of LOCALES) {
  test(`the header stays readable at 390 and nothing scrolls sideways (${locale})`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(localePath(locale, base));
    const title = page.locator('main h1');
    await expect(title).toBeVisible();
    // The title and description own the whole row; no header action squeezes them.
    expect((await title.boundingBox())!.width).toBeGreaterThan(320);
    expect(
      await title.evaluate(
        (element) =>
          element.getBoundingClientRect().height / parseFloat(getComputedStyle(element).lineHeight),
      ),
    ).toBeLessThan(2.5);
    await expect(page.locator('app-authoring-import-export-page > header button')).toHaveCount(0);
    for (const width of [390, 768, 900, 1440]) {
      await page.setViewportSize({ width, height: 900 });
      await noSidewaysScroll(page);
    }
  });
}

test('the export confirmation stays a compact dialog below 600px and returns focus', async ({
  page,
}) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(localePath('vi', base));
  await page.locator('[data-impex-export-tab]').click();
  const opener = page.locator('[data-export-download]');
  await opener.click();
  const dialog = page.getByRole('dialog');
  await expect(page.locator('[data-export-cancel]')).toBeFocused();
  await expect.poll(async () => (await dialog.boundingBox())!.x).toBeGreaterThan(0);
  const box = (await dialog.boundingBox())!;
  expect(box.width).toBeLessThan(390);
  expect(box.height).toBeLessThan(760);
  expect(box.y).toBeGreaterThan(0);
  await noSidewaysScroll(page);
  await page.keyboard.press('Escape');
  await expect(dialog).toHaveCount(0);
  await expect(opener).toBeFocused();
});

for (const width of [1440, 390]) {
  test(`a history entry shows its whole version number at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(localePath('vi', base));
    await pick(page);
    await page.locator('[data-import-version-view]').first().waitFor();
    await page.setViewportSize({ width, height: 900 });
    const value = page.locator('[data-import-history] .identity-chip__value').first();
    await expect(value).toHaveText(/^r\d+$/);
    const clipped = await value.evaluate((element) => {
      const chip = element.parentElement!.getBoundingClientRect();
      return (
        element.scrollWidth > element.clientWidth ||
        element.getBoundingClientRect().right > chip.right
      );
    });
    expect(clipped).toBe(false);
  });
}

test('a stacked history record leads with its version and keeps identifiers compact', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto(localePath('en', base));
  await pick(page);
  await page.locator('[data-import-version-view]').first().waitFor();
  await page.setViewportSize({ width: 390, height: 844 });
  const record = page.locator('[data-import-history] dl').first();
  await expect(record.locator('dt')).toHaveText([
    'Entity version',
    'Entity',
    'Created at (UTC)',
    'Author',
    'Actions',
  ]);
  // The first record has no author; no identifier anywhere in the history takes the long form.
  await expect(record.locator('.identifier.compact')).toHaveCount(1);
  await expect(page.locator('[data-import-history] .identifier:not(.compact)')).toHaveCount(0);
});

test('row errors and the import result are stated with an icon and words, not colour', async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto(localePath('en', withVariant(base, '?fixture.variant.importAuthoring=mixed')));
  await pick(page);
  await page.locator('[data-import-preview]').click();
  const refusal = page.locator('#import-file-refusal');
  await expect(refusal.locator('hlm-icon').first()).toBeVisible();
  await expect(refusal).not.toHaveText('');
  await expect(page.locator('[data-import-unverified]')).toBeVisible();
  await expect(page.locator('[data-import-confirm]')).toBeDisabled();
  await expect(page.locator('#import-confirm-hint')).toBeVisible();

  await page.goto(localePath('en', base));
  await pick(page);
  await page.locator('[data-import-preview]').click();
  await page.locator('[data-import-confirm]').click();
  const success = page.locator('[data-import-success] app-inline-feedback');
  await expect(success.locator('hlm-icon')).toBeVisible();
  await expect(success).toContainText('Import confirmed');
});
