// S789: every settings list insets its pager summary from the list edge, as the members list does,
// instead of letting it sit flush on the card.
import { expect, test, type Page } from '@playwright/test';

import { visit as visitSecrets } from './settings-secrets.helpers';
import {
  LOCALES,
  membersPath,
  ORG_ACME,
  SETTINGS_ADMIN_GRANTS,
  SETTINGS_AUDIT_ONLY_GRANTS,
  settingsTabPath,
  withVariants,
  localePath,
} from './support';

const LISTS: readonly {
  id: string;
  /** The box whose left edge the pager text is measured from: the list or its card. */
  box: string;
  open(page: Page, locale: 'en' | 'vi'): Promise<unknown>;
}[] = [
  {
    id: 'members',
    box: 'app-members-page app-data-table',
    open: (page, locale) => page.goto(withVariants(membersPath(locale), [SETTINGS_ADMIN_GRANTS])),
  },
  {
    id: 'audit',
    box: 'app-audit-page app-data-table',
    open: (page, locale) =>
      page.goto(withVariants(settingsTabPath(locale, 'audit'), [SETTINGS_AUDIT_ONLY_GRANTS])),
  },
  {
    id: 'security events',
    box: 'app-security-events-page app-data-table',
    open: (page, locale) =>
      page.goto(
        withVariants(localePath(locale, `/dev/settings-security-events/orgs/${ORG_ACME}`), [
          '?fixture.variant.listPermissions=settings-admin',
        ]),
      ),
  },
  {
    id: 'quota projects',
    box: '[data-quota-projects]',
    open: (page, locale) =>
      page.goto(
        withVariants(settingsTabPath(locale, 'quota-retention'), [
          SETTINGS_ADMIN_GRANTS,
          '?fixture.variant.getUsageSummary=per-project',
        ]),
      ),
  },
  {
    id: 'secrets',
    box: 'section[aria-labelledby="secret-list-title"]',
    open: visitSecrets,
  },
];

for (const locale of LOCALES) {
  for (const list of LISTS) {
    test(`${list.id} pager text is inset from the list edge (${locale})`, async ({ page }) => {
      await list.open(page, locale);
      for (const width of [1440, 390]) {
        await page.setViewportSize({ width, height: 900 });
        const text = page.locator('app-data-table-pager .page-range').first();
        await expect(text).not.toBeEmpty();
        const [range, box] = await Promise.all([
          text.boundingBox(),
          page.locator(list.box).first().boundingBox(),
        ]);
        const inset = range && box ? range.x - box.x : 0;
        // At least the cells' own inline padding (12px), and no more than a card's padding.
        expect(inset, `${width}px`).toBeGreaterThanOrEqual(12);
        expect(inset, `${width}px`).toBeLessThanOrEqual(24);
      }
    });
  }
}
