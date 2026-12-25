// The run detail's evidence panel, revision pin and decision region, exercised on the real
// fixture-backed page in both locale bundles and both theme token sets.
//
// Every case names the state it wants per operation, because the dev backend selects a document by
// `?fixture.variant.<operationId>=<variant>` and answers 501 for anything the corpus does not hold
// (the default `ok` decision body is `pending`, so a case that wants a verdict must ask for it).
// Assertions key on the regions' data hooks, except where localized labels are the contract:
// revision timestamps and the newer-revision banner are asserted exactly in both locales.
import { expect, test, type Page } from '@playwright/test';
import revisionsDocument from '../../../../fixtures/web-api/run-evidence-revisions/input.json';
import {
  runDetailPath,
  type RunDecisionVariant,
  type RunRevisionsVariant,
} from './run-detail.support';
import { expectNoA11yViolations } from '../a11y/axe-scan';
import { LOCALES, seedStoredTheme, THEMES, type ShellLocale } from './support';

/** Revisions arrive newest first: the newest is the default pin, the incomplete one is 2. */
const REVISIONS = revisionsDocument.body.items;
const NEWEST_REVISION = REVISIONS[0]!;
const INCOMPLETE_REVISION = REVISIONS[1]!;
const OLDEST_REVISION = REVISIONS[2]!;

const REVISION_TIMESTAMPS: Record<ShellLocale, Readonly<Record<number, string>>> = {
  en: {
    1: '10/31/2026, 8:00\u202fAM',
    2: '10/31/2026, 9:12\u202fAM',
    3: '10/31/2026, 10:30\u202fAM',
  },
  vi: {
    1: '08:00 31/10/2026',
    2: '09:12 31/10/2026',
    3: '10:30 31/10/2026',
  },
};

const BANNER_TITLE: Record<ShellLocale, string> = {
  en: 'A newer revision exists',
  vi: 'Đã có phiên bản mới hơn',
};

/** Only the selected panel mounts its contents. */
const EVIDENCE_TAB: Record<ShellLocale, string> = {
  en: 'Evidence',
  vi: 'Bằng chứng',
};

const DECISION_TAB: Record<ShellLocale, string> = {
  en: 'Latest live decision',
  vi: 'Quyết định hiện hành mới nhất',
};

/** Full labels pin the fixture's clock, short date and UTC suffix independently of production. */
function revisionText(locale: ShellLocale, revisionNo: number): string {
  const timestamp = REVISION_TIMESTAMPS[locale][revisionNo];
  if (!timestamp) throw new Error(`Missing expected timestamp for revision ${revisionNo}`);
  return `${locale === 'vi' ? 'Phiên bản' : 'Revision'} ${revisionNo} · ${timestamp} UTC`;
}

async function showTab(page: Page, name: string): Promise<void> {
  await page.locator('app-run-detail-page').getByRole('tab', { name }).click();
}

async function showDecision(page: Page, locale: ShellLocale): Promise<void> {
  await showTab(page, DECISION_TAB[locale]);
}

async function showEvidence(page: Page, locale: ShellLocale): Promise<void> {
  await showTab(page, EVIDENCE_TAB[locale]);
}

async function chooseRevision(page: Page, locale: ShellLocale, revisionNo: number): Promise<void> {
  await page.locator('[data-evidence-revision-select]').click();
  await page.getByRole('option', { name: revisionText(locale, revisionNo), exact: true }).click();
}

/** One review address: the review route, the run, and one variant per operation it reads. */
function detailPath(
  locale: ShellLocale,
  decision: RunDecisionVariant = 'ok',
  revisions: RunRevisionsVariant = 'ok',
  evidenceRevision?: number,
): string {
  return runDetailPath({
    locale,
    decision,
    tab: 'evidence',
    attempts: 'ok',
    revisions,
    evidenceRevision,
  });
}

async function ready(page: Page): Promise<void> {
  await expect(page.locator('app-run-detail-page')).toHaveAttribute(
    'data-run-detail-status',
    'ready',
  );
}

/** The page's own text, collapsed: the "no verdict anywhere" assertions read it once. */
async function pageText(page: Page): Promise<string> {
  return ((await page.locator('app-run-detail-page').textContent()) ?? '').replace(/\s+/g, ' ');
}

function pinnedRevision(page: Page): string | null {
  return new URL(page.url()).searchParams.get('evidence_revision');
}

for (const locale of LOCALES) {
  test(`a pending decision states pending and carries no verdict (${locale})`, async ({ page }) => {
    await page.goto(detailPath(locale));
    await ready(page);
    await showDecision(page, locale);

    const decision = page.locator('#decision-panel');
    await expect(decision.locator('[data-decision-pending]')).toBeVisible();
    const chip = decision.locator('app-decision-chip [data-tone]');
    await expect(chip).toHaveAttribute('data-tone', 'pending');
    await expect(chip.locator('.verdict__value')).toHaveText(
      locale === 'vi' ? 'Chưa đánh giá' : 'Not evaluated',
    );
    await expect(decision.locator('app-outcome-pill')).toHaveCount(0);
    await expect(decision.locator('[data-decision-provenance]')).toHaveCount(0);
    await expect(decision.locator('[data-decision-shadow]')).toHaveCount(0);

    // The summary describes the selected revision's collection, not a decision verdict.
    await showEvidence(page, locale);
    await expect(
      page.locator('.run-summary [data-evidence-completeness] [data-tone]'),
    ).toHaveAttribute('data-tone', 'success');
    await expect(page.locator('#evidence-panel [data-evidence-selected]')).toContainText(
      String(NEWEST_REVISION.revision_no),
    );
    await expect(page.locator('#evidence-panel [data-evidence-newer]')).toHaveCount(0);

    const text = await pageText(page);
    for (const verdict of ['PASS', 'FAIL', 'INCONCLUSIVE']) {
      expect(text, `a pending decision must not render ${verdict}`).not.toContain(verdict);
    }
    expect(pinnedRevision(page)).toBe(String(NEWEST_REVISION.revision_no));
  });

  test(`incomplete evidence and a FAIL decision show the missing shard (${locale})`, async ({
    page,
  }) => {
    await page.goto(detailPath(locale, 'evaluated-fail-missing-shard'));
    await ready(page);
    await showDecision(page, locale);

    const decision = page.locator('#decision-panel');
    await expect(decision.locator('app-decision-chip [data-tone]')).toHaveAttribute(
      'data-tone',
      'danger',
    );
    await expect(decision.locator('app-decision-chip')).toContainText('FAIL');
    await expect(decision.locator('[data-decision-revision] dd')).toHaveText(
      String(INCOMPLETE_REVISION.revision_no),
    );
    await expect(decision.locator('app-outcome-pill [data-tone]')).toHaveAttribute(
      'data-tone',
      'danger',
    );
    await expect(decision.locator('[data-decision-mismatch]')).toHaveCount(0);

    await showEvidence(page, locale);
    await expect(
      page.locator('.run-summary [data-evidence-completeness] [data-tone]'),
    ).toHaveAttribute('data-tone', 'warning');
    await expect(
      page.locator('#evidence-panel [data-evidence-missing] .reason-code code'),
    ).toHaveText(INCOMPLETE_REVISION.missing);
    await expect(page.locator('#evidence-panel [data-evidence-selected]')).toContainText(
      String(INCOMPLETE_REVISION.revision_no),
    );
    expect(pinnedRevision(page)).toBe(String(INCOMPLETE_REVISION.revision_no));

    const text = await pageText(page);
    expect(text, 'an incomplete evidence revision is never a PASS').not.toContain('PASS');
  });

  test(`an evaluated PASS decision renders its verdict, outcome and empty reasons (${locale})`, async ({
    page,
  }) => {
    await page.goto(detailPath(locale, 'evaluated-pass'));
    await ready(page);
    await showDecision(page, locale);

    const decision = page.locator('#decision-panel');
    await expect(decision.locator('app-decision-chip [data-tone]')).toHaveAttribute(
      'data-tone',
      'success',
    );
    await expect(decision.locator('app-decision-chip')).toContainText('PASS');
    await expect(decision.locator('app-outcome-pill [data-tone]')).toHaveAttribute(
      'data-tone',
      'success',
    );
    await expect(decision.locator('[data-decision-no-reasons]')).toBeVisible();
    await expect(decision.locator('[data-decision-mode] dd')).toHaveText(
      locale === 'vi' ? 'Đánh giá trực tiếp' : 'Live evaluation',
    );
    await expect(decision.locator('[data-decision-revision] dd')).toHaveText(
      String(OLDEST_REVISION.revision_no),
    );

    // The decision pins the revision it was evaluated at, and the banner names the newer one.
    await showEvidence(page, locale);
    await expect(page.locator('#evidence-panel [data-evidence-newer]')).toBeVisible();
    await expect(page.locator('#evidence-panel [data-evidence-newer]')).toContainText(
      BANNER_TITLE[locale],
    );
  });

  test(`a shadow decision never fills the live slot (${locale})`, async ({ page }) => {
    await page.goto(detailPath(locale, 'shadow-refused'));
    await ready(page);
    await showDecision(page, locale);

    const decision = page.locator('#decision-panel');
    await expect(decision.locator('[data-decision-shadow]')).toBeVisible();
    await expect(decision.locator('[data-decision-unavailable]')).toBeVisible();
    await expect(decision.locator('app-decision-chip')).toHaveCount(0);
    await expect(decision.locator('app-outcome-pill')).toHaveCount(0);

    const text = await pageText(page);
    expect(text, 'the refused shadow verdict must not appear').not.toContain('PASS');
  });

  test(`selecting an older revision pins it in the URL and keeps its own data (${locale})`, async ({
    page,
  }) => {
    await page.goto(detailPath(locale));
    await ready(page);

    const select = page.locator('[data-evidence-revision-select]');
    await expect(select).toHaveText(revisionText(locale, NEWEST_REVISION.revision_no));
    await expect(page.locator('#evidence-panel [data-evidence-newer]')).toHaveCount(0);

    await chooseRevision(page, locale, INCOMPLETE_REVISION.revision_no);

    await expect(page.locator('#evidence-panel [data-evidence-newer]')).toBeVisible();
    await expect(page.locator('#evidence-panel [data-evidence-newer]')).toContainText(
      BANNER_TITLE[locale],
    );
    await expect(page.locator('#evidence-panel [data-evidence-selected]')).toContainText(
      String(INCOMPLETE_REVISION.revision_no),
    );
    await expect(select).toContainText(revisionText(locale, INCOMPLETE_REVISION.revision_no));
    await expect.poll(() => pinnedRevision(page)).toBe(String(INCOMPLETE_REVISION.revision_no));

    // The pinned row's own completeness, missing reason and evaluation reference stay on screen,
    // and the pending decision region is untouched by the pin.
    const completeness = page.locator('.run-summary [data-evidence-completeness]');
    await expect(completeness.locator('[data-tone]')).toHaveAttribute('data-tone', 'warning');
    const qualifier =
      locale === 'vi' ? 'Phiên bản bằng chứng đang xem' : 'Selected evidence revision';
    await expect(completeness).toContainText(`${qualifier}: ${INCOMPLETE_REVISION.revision_no}`);
    await expect(
      page.locator('#evidence-panel [data-evidence-missing] .reason-code code'),
    ).toHaveText(INCOMPLETE_REVISION.missing);
    await expect(page.locator('#evidence-panel [data-evidence-evaluation]')).toContainText(
      String(INCOMPLETE_REVISION.evaluation_id),
    );
    await showDecision(page, locale);
    await expect(page.locator('#decision-panel [data-decision-pending]')).toBeVisible();
    expect(new URL(page.url()).searchParams.get('fixture.variant.getRunDecision')).toBe('ok');
  });

  test(`an evidence_revision deep link restores the pin over the decision's own revision (${locale})`, async ({
    page,
  }) => {
    await page.goto(
      detailPath(locale, 'evaluated-fail-missing-shard', 'ok', OLDEST_REVISION.revision_no),
    );
    await ready(page);

    const select = page.locator('[data-evidence-revision-select]');
    await expect(select).toHaveText(revisionText(locale, OLDEST_REVISION.revision_no));
    await expect(page.locator('#evidence-panel [data-evidence-newer]')).toBeVisible();
    await expect(page.locator('#evidence-panel [data-evidence-historical]')).toBeVisible();
    await expect(page.locator('#evidence-panel [data-evidence-selected]')).toContainText(
      String(OLDEST_REVISION.revision_no),
    );
    // The decision is still the accepted body, clearly scoped to its own revision.
    await showDecision(page, locale);
    await expect(page.locator('#decision-panel app-decision-chip')).toContainText('FAIL');
    await expect(page.locator('#decision-panel [data-decision-mismatch]')).toBeVisible();

    await page.reload();
    await ready(page);
    await expect(page.getByRole('tab', { name: DECISION_TAB[locale] })).toHaveAttribute(
      'aria-selected',
      'true',
    );
    await showEvidence(page, locale);
    await expect(select).toContainText(revisionText(locale, OLDEST_REVISION.revision_no));
    await expect(page.locator('#evidence-panel [data-evidence-newer]')).toBeVisible();
    await showDecision(page, locale);
    await expect(page.locator('#decision-panel [data-decision-mismatch]')).toBeVisible();
    expect(pinnedRevision(page)).toBe(String(OLDEST_REVISION.revision_no));
  });

  test(`a fragment lands on the attempt row and focuses it (${locale})`, async ({ page }) => {
    // The fixture's first attempt: its row id is the documented anchor shape.
    const anchor = 'attempt-4da7edd402de84998aaa51a9d5f3a67f44219ebd3f25424664882f8b722953e3-1';
    await page.goto(`${detailPath(locale)}#${anchor}`);
    await ready(page);

    const target = page.locator(`#${anchor}`);
    await expect(target).toBeVisible();
    await expect(target).toBeInViewport();
    await expect(target).toBeFocused();
  });

  test(`a run with no frozen revision says so and infers no verdict (${locale})`, async ({
    page,
  }) => {
    await page.goto(detailPath(locale, 'ok', 'empty'));
    await ready(page);

    await expect(page.locator('#evidence-panel [data-evidence-empty]')).toBeVisible();
    await expect(page.locator('[data-evidence-revision-select]')).toHaveCount(0);
    await showDecision(page, locale);
    await expect(page.locator('#decision-panel [data-decision-pending]')).toBeVisible();
    expect(pinnedRevision(page)).toBeNull();
    expect(await pageText(page)).not.toContain('PASS');
  });

  test(`a failed decision read and a failed revision read fail on their own regions (${locale})`, async ({
    page,
  }) => {
    await page.goto(detailPath(locale, 'unavailable', 'ok'));
    await ready(page);
    // The decision region owns its failure (the corpus answers a retryable 503 with Retry-After,
    // so the region renders the refusal window); the revision list still answers.
    await expect(page.locator('[data-evidence-revision-select]')).toHaveText(
      revisionText(locale, NEWEST_REVISION.revision_no),
    );
    await showDecision(page, locale);
    await expect(page.locator('#decision-panel app-retry-after')).toBeVisible();
    await expect(page.locator('#decision-panel app-decision-chip')).toHaveCount(0);

    await page.goto(detailPath(locale, 'ok', 'unavailable'));
    await ready(page);
    // The reverse: the evidence panel owns its failure and the pending decision stays. The same
    // retryable 503 gets the same refusal window there.
    await expect(page.locator('#evidence-panel app-retry-after')).toBeVisible();
    await expect(page.locator('[data-evidence-revision-select]')).toHaveCount(0);
    await showDecision(page, locale);
    await expect(page.locator('#decision-panel [data-decision-pending]')).toBeVisible();
    await expect(page.locator('app-run-header .run-summary')).toBeVisible();
  });
}

for (const locale of LOCALES) {
  for (const theme of THEMES) {
    test(`WCAG 2.2 AA across the evidence and decision states (${locale}, ${theme})`, async ({
      page,
    }) => {
      await seedStoredTheme(page, theme);

      await page.goto(detailPath(locale));
      await ready(page);
      await showDecision(page, locale);
      await expect(page.locator('#decision-panel [data-decision-pending]')).toBeVisible();
      await expectNoA11yViolations(page, `run detail pending ${locale}/${theme}`);

      await page.goto(detailPath(locale, 'evaluated-fail-missing-shard'));
      await ready(page);
      await expect(
        page.locator('#evidence-panel [data-evidence-missing] .reason-code code'),
      ).toHaveText(INCOMPLETE_REVISION.missing);
      await expectNoA11yViolations(page, `run detail incomplete evidence ${locale}/${theme}`);

      await page.goto(
        detailPath(locale, 'evaluated-fail-missing-shard', 'ok', OLDEST_REVISION.revision_no),
      );
      await ready(page);
      await expect(page.locator('#evidence-panel [data-evidence-newer]')).toBeVisible();
      await expectNoA11yViolations(page, `run detail revision banner ${locale}/${theme}`);

      await page.goto(detailPath(locale, 'ok', 'unavailable'));
      await ready(page);
      await expect(page.locator('#evidence-panel app-retry-after')).toBeVisible();
      await expectNoA11yViolations(page, `run detail evidence error ${locale}/${theme}`);

      await page.goto(detailPath(locale, 'unavailable', 'empty'));
      await ready(page);
      await showDecision(page, locale);
      await expect(page.locator('#decision-panel app-retry-after')).toBeVisible();
      await expectNoA11yViolations(page, `run detail decision error ${locale}/${theme}`);
    });
  }
}
