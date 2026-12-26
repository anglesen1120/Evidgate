// The route walk shared by the specs that visit every screen: each surface of the fixtures route
// table with the corpus session that reaches it, the ids and server state it needs, and the
// selector that proves it rendered.
import defaultGrants from '../../../../fixtures/web-api/permissions-list/input.json';
import limitedGrants from '../../../../fixtures/web-api/permissions-list-limited/input.json';
import onboardingGrants from '../../../../fixtures/web-api/permissions-list-onboarding/input.json';
import adminGrants from '../../../../fixtures/web-api/permissions-list-settings-admin/input.json';
import policyGrants from '../../../../fixtures/web-api/permissions-list-settings-policy-readonly/input.json';
import secretsGrants from '../../../../fixtures/web-api/permissions-list-settings-secrets-write/input.json';
import noTabGrants from '../../../../fixtures/web-api/permissions-list-settings-no-tab/input.json';
import usageGrants from '../../../../fixtures/web-api/permissions-list-usage-read/input.json';
import runFixture from '../../../../fixtures/web-api/run-detail/input.json';
import suiteFixture from '../../../../fixtures/web-api/suite-revision/input.json';

import { seedQuery, type OnboardingSeed } from './onboarding-support';
import { surfacesInRouteTable, type Surface } from './route-surfaces';
import { HEAD_ID } from './settings-policy.support';
import {
  ANONYMOUS_SESSION,
  LIMITED_GRANTS,
  ORG_ACME,
  PROJECT_STOREFRONT,
  SECRETS_LIST,
  SETTINGS_ADMIN_GRANTS,
  SETTINGS_NO_TAB_GRANTS,
  USAGE_READ_GRANTS,
} from './support';

/** A corpus session that grants a known set of codes, and the query that selects it. */
export interface GrantSet {
  readonly query: string;
  readonly codes: readonly string[];
}

/** The wizard's stepper: the one element every ready state of it renders. */
export const WIZARD = '[data-testid="onboarding-stepper"]';

/**
 * How each component proves it rendered. Every selector is one a sibling spec already relies on,
 * and the walk's own test fails when the route table grows a component this map does not name.
 */
export const READY: Readonly<Record<string, string>> = {
  LoginPage: 'app-login-page',
  CallbackPage: 'app-login-page',
  // Both link pages render the shared frame's heading for every state, including no-fragment.
  MagicLinkPage: 'app-magic-link-page #link-page-heading',
  InvitePage: 'app-invite-page #link-page-heading',
  ProjectOverviewPage: 'app-project-overview',
  OrgOverviewPage: 'app-org-overview',
  RouteStubPage: 'app-route-stub',
  PendingChangesPage: 'app-pending-changes-page[data-pending-phase="ready"]',
  ForbiddenPage: 'app-forbidden-page',
  NoOrganizationPage: 'app-no-organization-page',
  ServiceUnavailablePage: 'app-service-unavailable-page',
  NotFoundPage: 'app-not-found-page',
  UiGalleryComponent: 'app-ui-gallery',
  MembersPage: 'app-members-page[data-members-phase="ready"]',
  AuditPage: 'app-audit-page[data-audit-phase="ready"]',
  SettingsTabPlaceholderPage: 'app-settings-tab-placeholder',
  // The list renders one row per reference, so the first row is the surface's unique ready target.
  SecretsPage: 'app-secrets-page app-secret-reference-list [data-secret-reference]:first-child',
  ApiTokensPage: 'app-api-tokens-page [data-api-token-row]:first-child',
  SettingsNoTabsPage: 'app-settings-no-tabs',
  PolicyPage: 'app-policy-page[data-policy-phase="ready"]',
  QuotaPanelComponent: 'app-quota-panel[data-quota-state="ready"]',
  UsageCreditsPage: 'app-usage-credits-page[data-usage-phase="ready"]',
  RunListPage: 'app-run-list-page[data-run-list-status="ready"]',
  RunDetailPage: 'app-run-detail-page[data-run-detail-status="ready"]',
  SuiteCompositionComponent: 'app-suite-composition[data-suite-composition-status="ready"]',
  OnboardingShellComponent: WIZARD,
  SecurityEventsPage: 'app-security-events-page [data-security-apply]',
  CaseListPage: 'app-case-list-page [data-catalog-apply]',
  CaseMappingPage: 'app-case-mapping-page[data-mapping-status="ready"] app-data-table',
  AuthoringPage: 'app-authoring-page [data-authoring-breadcrumb]',
  ImportExportPage: 'app-authoring-import-export-page [data-impex-import-tab]',
  RequirementsPage: 'app-requirements-page app-requirements-list app-data-table',
  RequirementEditor: 'app-requirements-page app-requirement-editor form',
  AiSettingsPage: 'app-ai-settings-page [data-ai-save]',
  RoleProfilesPage:
    'app-role-profiles-page [data-role-profile="018f0000-0000-7000-8000-0000c1322001"]',
  RoleProfileEditorPage: 'app-role-profile-editor-page [data-role-form]',
  // The upload limits are read from the server, so their rows prove the input step holds content.
  GenerationPage: 'app-generation-page [data-attachment-limit]:first-child',
  ReportHistoryPage: 'app-report-history-page app-data-table',
  ReportBuilderPage: 'app-report-builder-page app-report-builder-form',
  ReportViewPage: 'app-report-view-page app-report-document-view',
  ManualRunListPage: 'app-manual-run-list-page app-page-header',
  ManualRunCreatePage: 'app-manual-run-create-page app-page-header',
  ManualRunPage: 'app-manual-run-page > :first-child',
  SharedReportPage: 'app-shared-report-page app-empty-pattern',
  TrackerIntegrationsPage: 'app-tracker-integrations-page [data-tracker-card="jira_cloud"]',
  TrackerConnectionIncompletePage: 'app-tracker-connection-incomplete-page',
  EditorPage: 'app-authoring-editor #case-title',
  // Review-only screens fed by static view models: the host element is their ready contract.
  ReleaseDecisionReviewPage: 'app-release-decision-review',
  StudioGalleryReviewPage: 'app-studio-gallery-review',
  StudioDraftEditorReviewPage: 'app-studio-draft-editor-review',
  StudioReviewMergeReviewPage: 'app-studio-review-merge-review',
  ReleaseListPage: 'app-release-list-page[data-list-status="ready"]',
  ReleaseViewPage:
    'app-release-view-page[data-release-status="ready"][data-decision-status="ready"]',
  QualityOverviewReviewPage: 'app-quality-overview-review',
  FailureInboxReviewPage: 'app-failure-inbox-review',
  FailureDetailReviewPage: 'app-failure-detail-review',
  InvestigationHistoryReviewPage: 'app-investigation-history-review',
  ArtifactViewerReviewPage: 'app-artifact-viewer-review',
  HealingQueueReviewPage: 'app-healing-queue-review',
  ShadowDetailReviewPage: 'app-shadow-detail-review-page',
  HealingApprovalReviewPage: 'app-healing-approval-review-page',
  KnowledgeLineageReviewPage: 'app-knowledge-lineage-review',
  MappingResolutionPage: 'app-mapping-resolution-review',
  AgentPoolsReviewPage: 'app-agent-pools-review',
  WebhooksReviewPage: 'app-webhooks-review',
  SupportAccessPage: 'app-support-access-page li:first-child [data-support-grant]',
  DeployTargetsReviewPage: 'app-deploy-targets-review',
  ScriptListPage: 'app-script-list-page[data-list-status="ready"] app-data-table',
  UiChangeProposalPage: 'app-ui-change-proposal-review',
  HealingSwitchPage: 'app-healing-switch-page [data-healing-editor="project"]',
};

/** The fields of a catalogue document the walk reads; the corpus rows carry more than this. */
interface PermissionCatalogue {
  readonly body: {
    readonly items: readonly { readonly code: string; readonly tenant_assignable: boolean }[];
  };
}

/** The client derives grants from the `tenant_assignable` rows alone, so the codes mirror that. */
function grantedCodes(catalogue: PermissionCatalogue): readonly string[] {
  return catalogue.body.items.filter((row) => row.tenant_assignable).map((row) => row.code);
}

/**
 * The corpus sessions a visit may pick from; every gated route has one that grants its codes, so
 * each surface is walked as a rendered page.
 */
const GRANTS: readonly GrantSet[] = [
  { query: '', codes: grantedCodes(defaultGrants) },
  { query: SETTINGS_ADMIN_GRANTS, codes: grantedCodes(adminGrants) },
  { query: LIMITED_GRANTS, codes: grantedCodes(limitedGrants) },
  {
    query: '?fixture.variant.listPermissions=settings-policy-readonly',
    codes: grantedCodes(policyGrants),
  },
  { query: '?fixture.variant.listPermissions=onboarding', codes: grantedCodes(onboardingGrants) },
  {
    query: '?fixture.variant.listPermissions=settings-secrets-write',
    codes: grantedCodes(secretsGrants),
  },
  { query: USAGE_READ_GRANTS, codes: grantedCodes(usageGrants) },
  {
    // The default catalogue plus `healing:triage`, merged in dev-fixtures for the learn-and-repair
    // review screens.
    query: '?fixture.variant.listPermissions=healing-triage',
    codes: [...grantedCodes(defaultGrants), 'healing:triage'],
  },
  {
    // A TypeScript specimen (dev-fixtures), not a corpus directory: the admin rows plus the
    // API token codes, so the dev-only token screen is walked as a rendered page.
    query: '?fixture.variant.listPermissions=settings-api-tokens-write',
    codes: [...grantedCodes(adminGrants), 'api_token:read', 'api_token:write', 'run:read'],
  },
  {
    // The admin rows plus the support codes, for the dev-only support access tab.
    query: '?fixture.variant.listPermissions=settings-support-access-approve',
    codes: [...grantedCodes(adminGrants), 'support:read', 'support:approve'],
  },
];

// The requirement editor's addresses only select a mode of the page, so the table walk, which
// lists mounted components, cannot see them.
const TABLE_SURFACES = surfacesInRouteTable();
export const SURFACES: readonly Surface[] = [
  ...TABLE_SURFACES,
  ...TABLE_SURFACES.filter(({ component }) => component === 'RequirementsPage').flatMap((page) =>
    ['new', ':requirementId'].map((mode) => ({
      ...page,
      path: `${page.path}/${mode}`,
      component: 'RequirementEditor',
    })),
  ),
];

/**
 * The Settings index renders only for a caller with `organization:read` and no tab, so it cannot
 * take any session that satisfies the entry guard: a broader one redirects to a tab first.
 */
const NO_TAB_SESSION: GrantSet = {
  query: SETTINGS_NO_TAB_GRANTS,
  codes: grantedCodes(noTabGrants),
};

/** The ids a route needs, from the corpus: the same rows the sibling specs open. */
export const IDS: Readonly<Record<string, string>> = {
  orgId: ORG_ACME,
  projectId: PROJECT_STOREFRONT,
  runId: runFixture.body.run_id,
  releaseId: 's805-pass',
  revisionId: suiteFixture.body.id,
  caseId: 'a4430000-0000-4000-8000-000000000001',
  reportId: 'b7140000-0000-4000-9000-000000000001',
  manualRunId: '018f0000-0000-7000-8100-000000000001',
  requirementId: 'a7130000-0000-4000-8000-000000000002',
  profileId: '018f0000-0000-7000-8000-0000c1322001',
};

/**
 * The corpus session that satisfies every guard on the way to a surface. A gated surface prefers a
 * session that names its codes (the plain catalogue is the one a signed-in visitor already holds),
 * and only falls back to the plain one when no other set covers it.
 */
function grantOf(permissions: readonly string[]): GrantSet | undefined {
  const covers = ({ codes }: GrantSet): boolean =>
    permissions.every((code) => codes.includes(code));
  const preferred = permissions.length === 0 ? GRANTS : GRANTS.filter(({ query }) => query !== '');
  return preferred.find(covers) ?? GRANTS.find(covers);
}

/** The session that reaches a surface: the index's own, every other surface's narrowest match. */
export const WALK: readonly { surface: Surface; grant: GrantSet }[] = SURFACES.map((surface) => {
  // The builder's route asks for read, but only a writer is shown its form.
  const needed =
    surface.component === 'ReportBuilderPage'
      ? [...surface.permissions, 'authoring:write']
      : surface.permissions;
  const grant = surface.component === 'SettingsNoTabsPage' ? NO_TAB_SESSION : grantOf(needed);
  // A surface whose codes no corpus session holds could only be asserted as a refusal; it must
  // fail the walk rather than drop out of it.
  if (grant === undefined) throw new Error(`No corpus session grants ${surface.path}`);
  return { surface, grant };
});

/** The server state a surface needs beyond its grant to reach the ready contract. */
export function dataVariants(surface: Surface): readonly string[] {
  switch (surface.component) {
    case 'LoginPage':
    case 'CallbackPage':
      return [ANONYMOUS_SESSION];
    case 'OnboardingShellComponent': {
      const seed: OnboardingSeed = surface.path.endsWith(':projectId')
        ? 'onboarding-project'
        : 'onboarding-empty';
      return [seedQuery(seed)];
    }
    case 'SecretsPage':
      return [SECRETS_LIST];
    case 'PolicyPage':
      return [`?revision=${HEAD_ID}`];
    case 'RunListPage':
      return ['?fixture.variant.listRuns=runs'];
    case 'ReleaseListPage':
      return ['?fixture.variant.listReleases=ok'];
    default:
      return [];
  }
}
