// Keep row-group order stable: first-match fixture selection depends on it.

import { FIXTURE_CATALOG_RUN_ROWS } from './fixture-catalog-run-rows';
import { FIXTURE_CATALOG_SESSION_ROWS } from './fixture-catalog-session-rows';
import { FIXTURE_CATALOG_RELEASE_ROWS } from './fixture-catalog-release-rows';
import { FIXTURE_CATALOG_SECURITY_ROWS } from './fixture-catalog-security-rows';
import { FIXTURE_CATALOG_SUPPORT_ROWS } from './fixture-catalog-support-rows';
import { FIXTURE_CATALOG_CASE_ROWS } from './fixture-catalog-case-rows';
import { FIXTURE_CATALOG_CASE_MAPPING_ROWS } from './fixture-catalog-case-mapping-rows';
import { FIXTURE_CATALOG_AUTHORING_ROWS } from './fixture-catalog-authoring-rows';
import { FIXTURE_CATALOG_AUTHORING_IMPEX_ROWS } from './fixture-catalog-authoring-impex-rows';
import { FIXTURE_CATALOG_AI_SETTINGS_ROWS } from './fixture-catalog-ai-settings-rows';
import { FIXTURE_CATALOG_ROLE_PROFILE_ROWS } from './fixture-catalog-role-profile-rows';
import { FIXTURE_CATALOG_INCIDENT_ROWS } from './fixture-catalog-incident-rows';
import { FIXTURE_CATALOG_AUTHORING_PENDING_ROWS } from './fixture-catalog-authoring-pending-rows';
import { FIXTURE_CATALOG_AUTHORING_GENERATION_ROWS } from './fixture-catalog-authoring-generation-rows';
import { FIXTURE_CATALOG_AUTHORING_EDITOR_ROWS } from './fixture-catalog-authoring-editor-rows';
import { FIXTURE_CATALOG_REQUIREMENT_ROWS } from './fixture-catalog-requirement-rows';
import { FIXTURE_CATALOG_REPORT_ROWS } from './fixture-catalog-report-rows';
import { FIXTURE_CATALOG_TRACKER_ROWS } from './fixture-catalog-tracker-rows';
import { FIXTURE_CATALOG_USAGE_ROWS } from './fixture-catalog-usage-rows';
import { FIXTURE_CATALOG_EVIDENCE_ROWS } from './fixture-catalog-evidence-rows';
import { FIXTURE_CATALOG_RUN_DETAIL_FIT_ROWS } from './fixture-catalog-run-detail-fit-rows';
import { FIXTURE_CATALOG_RUN_LIST_FIT_ROWS } from './fixture-catalog-run-list-fit-rows';
import type { FixtureCatalogRow } from './fixture-document';

export const FIXTURE_CATALOG: readonly FixtureCatalogRow[] = [
  ...FIXTURE_CATALOG_SESSION_ROWS,
  ...FIXTURE_CATALOG_RUN_ROWS,
  ...FIXTURE_CATALOG_RELEASE_ROWS,
  ...FIXTURE_CATALOG_SECURITY_ROWS,
  ...FIXTURE_CATALOG_SUPPORT_ROWS,
  ...FIXTURE_CATALOG_CASE_ROWS,
  ...FIXTURE_CATALOG_CASE_MAPPING_ROWS,
  ...FIXTURE_CATALOG_AUTHORING_ROWS,
  ...FIXTURE_CATALOG_AUTHORING_IMPEX_ROWS,
  ...FIXTURE_CATALOG_AI_SETTINGS_ROWS,
  ...FIXTURE_CATALOG_ROLE_PROFILE_ROWS,
  ...FIXTURE_CATALOG_AUTHORING_PENDING_ROWS,
  ...FIXTURE_CATALOG_AUTHORING_EDITOR_ROWS,
  ...FIXTURE_CATALOG_REQUIREMENT_ROWS,
  ...FIXTURE_CATALOG_REPORT_ROWS,
  ...FIXTURE_CATALOG_INCIDENT_ROWS,
  ...FIXTURE_CATALOG_TRACKER_ROWS,
  ...FIXTURE_CATALOG_USAGE_ROWS,
  ...FIXTURE_CATALOG_AUTHORING_GENERATION_ROWS,
  ...FIXTURE_CATALOG_EVIDENCE_ROWS,
  ...FIXTURE_CATALOG_RUN_DETAIL_FIT_ROWS,
  ...FIXTURE_CATALOG_RUN_LIST_FIT_ROWS,
  {
    name: 'api-token-revoke-ok',
    derived: true,
    document: {
      operation_id: 'revokeApiToken',
      variant: 'ok',
      status: 204,
      headers: { 'X-Request-Id': '018f0000-0000-7000-8000-0000000000d4' },
      latency_ms: 0,
    },
  },
];

/** One catalog entry: the corpus directory name, the document it holds and the cursor it answers. */
export type FixtureEntry = (typeof FIXTURE_CATALOG)[number];
