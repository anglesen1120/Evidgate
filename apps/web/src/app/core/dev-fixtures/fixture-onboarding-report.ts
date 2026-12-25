// The wizard's report comparison states, computed here like the sign-in provider lists. A review
// picks them with `?fixture.variant.listRunReports=`, `…getReportComparison=` and
// `…getArtifactDownloadUrl=forbidden`; `listPermissions=onboarding-artifacts` adds `artifact:read`
// to the wizard's grants.

import type { HttpRequest } from '@angular/common/http';
import type { PermissionListResponse, ReportComparison, RunReport } from '@evidgate/sdk';

import { findFixtureEntry } from './fixture-catalog';
import type { FixtureEntry } from './fixture-catalog-entries';
import { queryParameter } from './fixture-routes';

/** Served by no network: a browser spec answers it itself. */
export const REPORT_DOWNLOAD_URL = 'https://storage.fixture.test/sample-report.xml';

const ARTIFACT_ID = '018f0000-0000-7000-8000-00000000ab01';
const REPORT_ID = '018f0000-0000-7000-8000-00000000ab11';
const OLDER_REPORT_ID = '018f0000-0000-7000-8000-00000000ab10';
const PAGE = 100;

const REPORT: RunReport = {
  report_id: REPORT_ID,
  raw_report_artifact_id: ARTIFACT_ID,
  producer_kind: 'pytest-junit',
  parser_id: 'junit',
  parser_version: '1',
  outcome: 'mapped',
  reason: null,
  reprocessed: false,
  created_at: '2026-10-20T08:05:00Z',
};
const OLDER: RunReport = {
  ...REPORT,
  report_id: OLDER_REPORT_ID,
  outcome: 'partial',
  reprocessed: true,
  created_at: '2026-10-19T08:05:00Z',
};

type Case = ReportComparison['cases'][number];

const caseRow = (index: number): Case => ({
  case_ref: `TC-${String(index + 1).padStart(3, '0')}`,
  declared_status: index % 7 === 0 ? 'failed' : 'passed',
  observed_events: index % 50 === 0 ? 2 : 1,
  discrepancies: [],
});

const HOSTILE: readonly Case[] = [
  {
    case_ref: '<img src=x onerror=alert(1)> \u202Eelif.exe',
    declared_status: '<script>alert(1)</script>',
    observed_events: 3,
    discrepancies: [],
  },
  { case_ref: 'x'.repeat(300), declared_status: null, observed_events: 1, discrepancies: [] },
];

const MATCH: ReportComparison = {
  report_id: REPORT_ID,
  run_id: '018f0000-0000-7000-8000-000000000021',
  raw_report_artifact_id: ARTIFACT_ID,
  producer_kind: 'pytest-junit',
  parser_id: 'junit',
  parser_version: '1',
  reason: null,
  discrepancies: [],
  discrepancy_counts: [],
  summary: {
    declared_tests: 3,
    declared_failures: 1,
    declared_errors: 0,
    declared_skipped: 0,
    observed_tests: 3,
    observed_failures: 1,
    observed_errors: 0,
    observed_skipped: 0,
    status: 'mapped',
  },
  cases: [0, 1, 2].map(caseRow),
  next_cursor: null,
};

const CODES = [
  'count_mismatch',
  'status_mismatch',
  'unmapped_case',
  'duplicate_case',
  'identity_dropped',
  'later_code',
];

/** `null` where the body carries a word the generated unions do not list yet. */
function comparisonBody(variant: string, cursor: number): unknown {
  const summary = MATCH.summary;
  switch (variant) {
    case 'ok':
      return MATCH;
    case 'partial':
      return {
        ...MATCH,
        discrepancies: CODES,
        discrepancy_counts: CODES.map((code, index) => ({ code, count: index + 1 })),
        summary: { ...summary, declared_tests: 5, declared_skipped: null, status: 'partial' },
      };
    case 'malformed':
    case 'unsupported':
      return {
        ...MATCH,
        reason: variant === 'malformed' ? 'dtd_prohibited' : 'unknown_producer_kind',
        discrepancies: variant === 'malformed' ? ['malformed'] : [],
        summary: {
          declared_tests: null,
          declared_failures: null,
          declared_errors: null,
          declared_skipped: null,
          observed_tests: 0,
          observed_failures: 0,
          observed_errors: 0,
          observed_skipped: 0,
          status: variant,
        },
        cases: [],
      };
    case 'large': {
      const all = 201;
      const end = Math.min(cursor + PAGE, all);
      return {
        ...MATCH,
        summary: { ...summary, declared_tests: all, observed_tests: all },
        cases: Array.from({ length: end - cursor }, (_, index) => caseRow(cursor + index)),
        next_cursor: end < all ? String(end) : null,
      };
    }
    case 'hostile':
      return { ...MATCH, producer_kind: '<b>junit</b>\u202E', cases: HOSTILE };
    default:
      return undefined;
  }
}

/** Status, code and server message of each refused read. */
const REFUSALS: Readonly<Record<string, readonly [number, string, string]>> = {
  forbidden: [403, 'forbidden', 'Fixture: reading this run’s reports needs run:read.'],
  'not-found': [404, 'not_found', 'Fixture: no such run.'],
  'rate-limited': [429, 'rate_limited', 'Fixture: read burst limit reached.'],
  unavailable: [503, 'unavailable', 'Fixture: the report store is unavailable.'],
  'sensitivity-forbidden': [
    403,
    'sensitivity_forbidden',
    'Fixture: this artifact needs a higher sensitivity clearance.',
  ],
};

function entry(
  operation: string,
  variant: string,
  status: number,
  body: unknown,
  headers: Record<string, string> = {},
): FixtureEntry {
  return {
    name: `onboarding-report-${operation}-${variant}`,
    document: { operation_id: operation, variant, status, headers, latency_ms: 0, body },
  };
}

function refusal(operation: string, variant: string): FixtureEntry | undefined {
  const refused = REFUSALS[variant];
  if (refused === undefined) return undefined;
  const [status, code, message] = refused;
  return entry(
    operation,
    variant,
    status,
    {
      error: {
        code,
        message,
        request_id: '018f0000-0000-7000-8000-00000000ab99',
        retryable: status === 429 || status === 503,
        details: [],
      },
    },
    status === 429 ? { 'Retry-After': '2' } : {},
  );
}

function reportList(variant: string, cursor: string | null): FixtureEntry | undefined {
  const operation = 'listRunReports';
  const pages: Readonly<Record<string, readonly RunReport[]>> = {
    ok: [REPORT, OLDER],
    single: [REPORT],
    hostile: [{ ...REPORT, producer_kind: '<b>junit</b>\u202E' }],
    empty: [],
    many: cursor === null ? [REPORT] : [OLDER],
  };
  const items = pages[variant];
  if (items === undefined) return refusal(operation, variant);
  return entry(operation, variant, 200, {
    items,
    next_cursor: variant === 'many' && cursor === null ? 'older' : null,
    unread: [],
  });
}

/** The wizard's grants plus `artifact:read`, for the download states. */
export function findReportPermissionsFixture(variant: string): FixtureEntry | undefined {
  if (variant !== 'onboarding-artifacts') return undefined;
  const base = findFixtureEntry('listPermissions', 'onboarding');
  if (!base) return undefined;
  const page = base.document.body as PermissionListResponse;
  const first = page.items[0];
  if (!first) return undefined;
  return entry('listPermissions', 'onboarding-artifacts', 200, {
    ...page,
    items: [...page.items, { ...first, code: 'artifact:read', resource: 'artifact' }],
  });
}

/** `undefined` leaves the request to the rest of the backend. */
export function findOnboardingReportFixture(
  request: HttpRequest<unknown>,
  path: string,
  variantFor: (operationId: string) => string,
): FixtureEntry | undefined {
  if (request.method !== 'GET') return undefined;
  const cursor = queryParameter(request.urlWithParams, 'cursor');
  if (/^\/runs\/[^/]+\/reports$/.test(path)) {
    return reportList(variantFor('listRunReports'), cursor);
  }
  if (/^\/runs\/[^/]+\/reports\/[^/]+\/comparison$/.test(path)) {
    const operation = 'getReportComparison';
    const variant = variantFor(operation);
    const body = comparisonBody(variant, Number(cursor ?? 0));
    return body === undefined ? refusal(operation, variant) : entry(operation, variant, 200, body);
  }
  if (path === `/artifacts/${ARTIFACT_ID}/download-url`) {
    const operation = 'getArtifactDownloadUrl';
    const variant = variantFor(operation);
    return variant === 'ok'
      ? entry(operation, variant, 200, {
          artifact_id: ARTIFACT_ID,
          download_url: REPORT_DOWNLOAD_URL,
          expires_at: '2099-01-01T00:00:00Z',
        })
      : refusal(operation, variant);
  }
  return undefined;
}
