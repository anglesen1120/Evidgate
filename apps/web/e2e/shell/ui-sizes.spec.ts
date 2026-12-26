// One button size, smaller page titles, balanced KPI words and empty states, on every screen the
// fixtures build mounts. Each screen is loaded once and resized through desktop, tablet and phone;
// a test fails with every violation of its screen, and prints what the size rule left alone.
import { expect, test, type Page } from '@playwright/test';

import collecting from '../../../../fixtures/web-api/run-detail-collecting/input.json';

import { openMemberAction, MEMBER_ROWS } from './member-controls';
import { grant, runPath, RUN } from './manual-runs.support';
import { fillParams } from './route-surfaces';
import { dataVariants, IDS, READY, WALK } from './route-walk';
import { REPORT_ID, reportsPath } from './report.support';
import { PAYMENTS, PROFILES, WRITER } from './role-profiles.support';
import { TRACKER_WRITER, trackersPath, variant } from './tracker.support';
import {
  LOCALES,
  MEMBERS_EMPTY_LIST,
  ORG_ACME,
  PROJECT_STOREFRONT,
  SECRETS_LIST,
  SECRETS_WRITE_GRANTS,
  SETTINGS_ADMIN_GRANTS,
  SETTINGS_AUDIT_ONLY_GRANTS,
  localePath,
  membersPath,
  secretsReviewPath,
  settingsTabPath,
  withVariants,
  type ShellLocale,
} from './support';
import { DESKTOP, PHONE, TABLET, emptyMeasurement, measure, report } from './ui-sizes.support';

test.describe.configure({ mode: 'parallel' });

const HEIGHTS: Readonly<Record<number, number>> = { [DESKTOP]: 900, [TABLET]: 1024, [PHONE]: 844 };

interface Visit {
  readonly label: string;
  readonly component: string;
  readonly path: string;
  readonly queries: readonly string[];
  /** Replaces the component's readiness selector where a state renders something else. */
  readonly ready?: string;
  /** Proof that the KPI and empty-state selectors match on the screens built to show them. */
  readonly minKpis?: number;
  readonly minEmpty?: number;
}

/** The dashboards fill every widget; the default fixtures answer most of them with "no data". */
const ORG_DASHBOARD = `?${[
  'listPermissions',
  'listProjects',
  'listRuns',
  'listMemberships',
  'getUsageSummary',
  'listAudit',
]
  .map((operation) => `fixture.variant.${operation}=dashboard`)
  .join('&')}`;

/** Screens that look different once the fixtures hold data, or none. */
const STATES = [
  {
    path: '/orgs/:orgId/projects/:projectId/overview',
    label: 'project overview, filled',
    extra: ['?fixture.variant.listPermissions=dashboard'],
    minKpis: 5,
  },
  { path: '/orgs/:orgId/overview', label: 'org overview, filled', extra: [ORG_DASHBOARD] },
  {
    path: '/orgs/:orgId/members',
    label: 'members, empty list',
    extra: [SETTINGS_ADMIN_GRANTS, MEMBERS_EMPTY_LIST],
    minEmpty: 1,
  },
  {
    path: '/orgs/:orgId/projects/:projectId/authoring',
    label: 'function tree, empty',
    extra: ['?fixture.variant.listAuthoringTree=empty', '?fixture.variant.listManualCases=empty'],
    ready: 'app-authoring-page app-empty-pattern',
    minEmpty: 1,
  },
  {
    path: '/orgs/:orgId/audit',
    label: 'audit, empty',
    extra: ['?fixture.variant.listAudit=empty'],
    minEmpty: 1,
  },
  {
    path: '/dev/catalog-list/orgs/:orgId/projects/:projectId',
    label: 'case list, empty',
    extra: ['?fixture.variant.listCases=empty'],
    minEmpty: 1,
  },
  {
    path: '/orgs/:orgId/projects/:projectId/trackers',
    label: 'integrations, connected',
    extra: [TRACKER_WRITER, variant('listTrackerConnections', 'jira-active,linear-needs-reauth')],
  },
];

const SURFACE_VISITS: readonly Visit[] = WALK.map(({ surface, grant: session }) => ({
  label: surface.path,
  component: surface.component,
  path: fillParams(surface.path, IDS),
  // The wizard seed carries its own grant toggle, so a second one would be ambiguous.
  queries: [
    ...(surface.component === 'OnboardingShellComponent' ? [] : [session.query]),
    ...dataVariants(surface),
  ],
}));

const STATE_VISITS: readonly Visit[] = STATES.map(({ path, label, extra, ...expected }) => {
  const entry = WALK.find(({ surface }) => surface.path === path);
  if (entry === undefined) throw new Error(`The route table no longer mounts ${path}`);
  const ownsGrant = extra.some((query) => query.includes('listPermissions'));
  return {
    label: `${label} (${path})`,
    component: entry.surface.component,
    path: fillParams(path, IDS),
    queries: [...(ownsGrant ? [] : [entry.grant.query]), ...dataVariants(entry.surface), ...extra],
    ...expected,
  };
});

test('the walk finds the screens of the fixtures build', () => {
  expect(SURFACE_VISITS.length).toBeGreaterThanOrEqual(70);
  expect(new Set(SURFACE_VISITS.map(({ label }) => label)).size).toBe(SURFACE_VISITS.length);
});

async function resize(page: Page, width: number): Promise<void> {
  await page.setViewportSize({ width, height: HEIGHTS[width] ?? 900 });
}

for (const locale of LOCALES) {
  for (const visit of [...SURFACE_VISITS, ...STATE_VISITS]) {
    test(`sizes ${visit.label} (${locale})`, async ({ page }) => {
      await resize(page, DESKTOP);
      const address = withVariants(localePath(locale, visit.path), visit.queries);
      await page.goto(address);
      const ready = visit.ready ?? READY[visit.component];
      if (ready === undefined) throw new Error(`No readiness contract for ${visit.component}`);
      await expect(page.locator(ready), address).toBeVisible();
      // The gallery shows loading states on purpose; every other screen settles first.
      if (visit.component !== 'UiGalleryComponent') {
        await expect(page.locator('[aria-busy="true"]:visible'), address).toHaveCount(0);
      }

      const result = emptyMeasurement();
      for (const width of [DESKTOP, TABLET, PHONE]) {
        await resize(page, width);
        await measure(page, page.locator('body'), width, result);
      }
      report(`${locale} ${visit.label}`, result);

      expect(result.buttons).toBeGreaterThan(0);
      expect(result.kpis).toBeGreaterThanOrEqual(visit.minKpis ?? 0);
      expect(result.emptyStates).toBeGreaterThanOrEqual(visit.minEmpty ?? 0);
      expect(result.violations, `${result.violations.length} violations on ${address}`).toEqual([]);
    });
  }
}

/** A write action: below 768px the screen offers no control that opens it. */
const WIDE: readonly number[] = [DESKTOP, TABLET];

interface DialogCase {
  readonly family: string;
  readonly address: (locale: ShellLocale) => string;
  readonly open: (page: Page) => Promise<void>;
  /** Where the screen offers the control that opens it; everywhere when absent. */
  readonly widths?: readonly number[] | undefined;
}

const SCOPE = `/orgs/${ORG_ACME}/projects/${PROJECT_STOREFRONT}`;

/** Clicks the first control of a kind: the dialog it opens is the family's sample. */
function press(selector: string): (page: Page) => Promise<void> {
  return (page) => page.locator(`${selector}:visible`).first().click();
}

/** The address a screen is walked at, so its dialog opens over the same session and data. */
function walked(path: string): (locale: ShellLocale) => string {
  const visit = SURFACE_VISITS.find(({ label }) => label === path);
  if (visit === undefined) throw new Error(`The route table no longer mounts ${path}`);
  return (locale) => withVariants(localePath(locale, visit.path), visit.queries);
}

/** A screen whose dialog opens from one control, named by a selector that reads in every locale. */
function opened(
  family: string,
  path: string,
  selector: string,
  widths?: readonly number[],
): DialogCase {
  return { family, address: walked(path), open: press(selector), widths };
}

const PROJECT_DEV = (area: string): string => `/dev/${area}/orgs/:orgId/projects/:projectId`;
const ORG_DEV = (area: string): string => `/dev/${area}/orgs/:orgId`;
const PROJECT_ROUTE = '/orgs/:orgId/projects/:projectId';

/** One dialog per screen family. */
const DIALOGS: readonly DialogCase[] = [
  {
    family: 'members, invite',
    widths: WIDE,
    address: (locale) => withVariants(membersPath(locale), [SETTINGS_ADMIN_GRANTS]),
    open: press('[data-members-invite-open]'),
  },
  {
    family: 'members, edit role',
    widths: WIDE,
    address: (locale) => withVariants(membersPath(locale), [SETTINGS_ADMIN_GRANTS]),
    open: async (page) => {
      const active = page.locator('[data-members-status="active"]');
      await openMemberAction(
        page,
        page.locator(MEMBER_ROWS).filter({ has: active }).first(),
        'edit-open',
      );
    },
  },
  {
    family: 'secrets',
    address: (locale) =>
      withVariants(secretsReviewPath(locale), [SECRETS_WRITE_GRANTS, SECRETS_LIST]),
    open: press('[data-secret-inspect]'),
  },
  {
    family: 'api tokens',
    address: (locale) =>
      withVariants(localePath(locale, `/dev/settings-api-tokens/orgs/${ORG_ACME}`), [
        '?fixture.variant.listPermissions=settings-api-tokens-write',
      ]),
    open: press('[data-api-inspect]'),
  },
  {
    family: 'audit record',
    address: (locale) =>
      withVariants(settingsTabPath(locale, 'audit'), [SETTINGS_AUDIT_ONLY_GRANTS]),
    open: press('[data-audit-view]'),
  },
  {
    family: 'run cancel',
    address: (locale) =>
      withVariants(localePath(locale, `/dev/run-detail${SCOPE}/runs/${collecting.body.run_id}`), [
        '?fixture.variant.listPermissions=run-actions',
        '?fixture.variant.getRun=detail-cancel-poll',
      ]),
    open: press('[data-run-cancel-trigger]'),
  },
  {
    family: 'function tree node',
    address: (locale) =>
      withVariants(localePath(locale, `/dev/authoring-tree${SCOPE}`), [
        '?fixture.variant.listPermissions=settings-policy-readonly',
      ]),
    open: async (page) => {
      await page.locator('[data-node-details]').first().focus();
      await page.keyboard.press('Enter');
    },
  },
  {
    family: 'generation preflight',
    widths: WIDE,
    address: (locale) => localePath(locale, `${SCOPE}/generation`),
    open: async (page) => {
      await page.locator('textarea[name=requirement]').fill('Customers can pay an order by card.');
      await page.locator('app-generation-input-stage [role=combobox]').click();
      await page.getByRole('option').first().click();
      await page.locator('[data-generation-analyse]').click();
      await page.locator('[data-generation-generate]').click();
    },
  },
  {
    family: 'pending changes apply',
    widths: WIDE,
    address: (locale) =>
      withVariants(localePath(locale, `${SCOPE}/pending-changes`), [
        '?fixture.variant.listPermissions=authoring-editor-write',
        '?fixture.variant.listAuthoringChanges=ok',
      ]),
    open: press('[data-pending-apply]'),
  },
  {
    family: 'manual run close',
    address: (locale) => runPath(locale, RUN.open, [grant('write')]),
    open: press('[data-close-run]'),
  },
  {
    family: 'report share',
    widths: WIDE,
    address: (locale) =>
      reportsPath(locale, `/${REPORT_ID}`, ['?fixture.variant.listPermissions=ai-settings-write']),
    open: press('[data-share-new]'),
  },
  {
    family: 'webhook record',
    address: (locale) => localePath(locale, `/dev/webhooks${SCOPE}`),
    open: (page) =>
      page
        .getByRole('row')
        .filter({ hasText: 'wh-19' })
        .first()
        .locator('button[aria-haspopup="dialog"]')
        .click(),
  },
  opened('release decision', PROJECT_DEV('release-decision'), '[data-view]'),
  opened('failure triage', PROJECT_DEV('failure-detail'), '[data-state]', WIDE),
  opened('healing queue', PROJECT_DEV('healing-queue'), '[data-review-selected]'),
  opened('mapping record', PROJECT_DEV('mapping-resolution'), '[data-row]'),
  opened('generated script', PROJECT_DEV('generated-scripts'), '[data-script-return]'),
  opened('artifact', PROJECT_DEV('artifact-viewer'), '[data-inspect]'),
  opened('case catalog', PROJECT_DEV('catalog-list'), '[data-catalog-view]'),
  opened('studio gallery', PROJECT_DEV('studio-gallery'), '[data-gallery-view]'),
  opened('knowledge lineage', PROJECT_DEV('knowledge-lineage'), '[data-revoke]', WIDE),
  opened('deploy target', PROJECT_DEV('deploy-targets'), '[data-view]'),
  opened('agent pool', PROJECT_DEV('agent-pools'), '[data-view-record]'),
  opened('ui change proposal', PROJECT_DEV('ui-change-proposal'), '[data-state]', WIDE),
  opened('policy', ORG_DEV('settings-policy'), '[data-policy-view]'),
  opened('security events', ORG_DEV('settings-security-events'), '[data-security-inspect]'),
  opened('support access', ORG_DEV('settings-support-access'), '[data-support-revoke]', WIDE),
  opened('quota', '/orgs/:orgId/settings/quota-retention', '[data-quota-view]'),
  opened('onboarding', '/orgs/:orgId/onboarding/:projectId', '[data-onboarding-record]'),
  opened(
    'org overview',
    '/orgs/:orgId/overview',
    'app-org-overview button[aria-haspopup="dialog"]',
  ),
  opened(
    'requirements',
    `${PROJECT_ROUTE}/authoring/requirements`,
    'app-requirements-list button[aria-haspopup="dialog"]',
  ),
  opened('case editor', `${PROJECT_ROUTE}/authoring/cases/:caseId`, '[data-unlink]', WIDE),
  {
    family: 'export',
    address: walked(`${PROJECT_ROUTE}/authoring/import-export`),
    open: async (page) => {
      await page.locator('[data-impex-export-tab]').click();
      await page.locator('[data-export-download]').click();
    },
  },
  {
    family: 'AI settings version',
    address: (locale) =>
      withVariants(localePath(locale, `${SCOPE}/ai-settings`), [
        '?fixture.variant.listPermissions=ai-settings-write',
        '?fixture.variant.getProjectAiSettings=ok',
      ]),
    open: async (page) => {
      await page.locator('[data-ai-history-tab]').click();
      await page.locator('[data-ai-version-view]').first().click();
    },
  },
  {
    family: 'dashboard run',
    address: (locale) =>
      withVariants(localePath(locale, `${SCOPE}/overview`), [
        '?fixture.variant.listPermissions=dashboard',
      ]),
    open: press('[data-dashboard-run-view]'),
  },
  {
    family: 'healing switch off',
    // The one-press containment button is the phone's; a desktop changes the mode and saves.
    widths: [PHONE],
    address: (locale) =>
      withVariants(localePath(locale, `/dev/healing-switch${SCOPE}`), [
        '?fixture.variant.listPermissions=healing-configure',
      ]),
    open: press('[data-healing-editor="project"] [data-healing-disable]'),
  },
  {
    family: 'tracker disconnect',
    widths: WIDE,
    address: (locale) =>
      trackersPath(locale, [TRACKER_WRITER, variant('listTrackerConnections', 'jira-active')]),
    open: press('[data-tracker-disconnect]'),
  },
  {
    family: 'tracker withdraw',
    widths: WIDE,
    address: (locale) =>
      trackersPath(locale, [TRACKER_WRITER, variant('listTrackerConnections', 'jira-may-file')]),
    open: press('[data-tracker-withdraw]'),
  },
  {
    family: 'role profile retire',
    widths: WIDE,
    address: (locale) => withVariants(localePath(locale, `${PROFILES}/${PAYMENTS}`), [WRITER]),
    open: press('[data-role-retire="retire"]'),
  },
];

// A test per width, not a resize: crossing the phone breakpoint closes some dialogs, and a second
// load in one tab restores the first one's draft.
for (const locale of LOCALES) {
  for (const { family, address, open, widths } of DIALOGS) {
    for (const width of widths ?? [DESKTOP, TABLET, PHONE]) {
      test(`sizes in the dialog of ${family} at ${width}px (${locale})`, async ({ page }) => {
        await resize(page, width);
        await page.goto(address(locale));
        await open(page);
        const dialog = page.locator('[role="dialog"]:visible, [role="alertdialog"]:visible').last();
        await expect(dialog).toBeVisible();

        const result = emptyMeasurement();
        await measure(page, dialog, width, result);
        report(`${locale} dialog ${family}`, result);

        expect(result.buttons).toBeGreaterThan(0);
        expect(result.violations, `${result.violations.length} violations in ${family}`).toEqual(
          [],
        );
      });
    }
  }
}
