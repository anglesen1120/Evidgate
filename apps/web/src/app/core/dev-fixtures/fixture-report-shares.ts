// The share-link fixture scenario: links issued, listed and revoked per report in memory, and the
// anonymous read of one frozen snapshot by token. State lives in the instance, so a fresh backend
// starts with no links; the well-known token below is the one answer that survives a fresh load.

import type { HttpRequest } from '@angular/common/http';
import type {
  ErrorEnvelopeDetail,
  SharedTestReportDto,
  TestReportDetailDto,
  TestReportShareCreatedDto,
  TestReportShareDto,
} from '@evidgate/sdk';
import { newUuid } from '../http/random-id';
import type { FixtureEntry } from './fixture-catalog';
import { findFixtureEntry } from './fixture-catalog';
import { queryParameter } from './fixture-routes';
import { objectBody } from './fixture-requirements';
import { answer, pageOf } from './fixture-requirement-seed';
import { reportId, seedReports } from './fixture-report-seed';

type VariantFor = (operation: string) => string;

interface LinkRecord {
  readonly shareId: string;
  readonly project: string;
  readonly report: string;
  readonly token: string;
  readonly createdAt: number;
  readonly expiresAt: number;
  readonly sequence: number;
  revokedAt: number | null;
}

interface Refusal {
  readonly status: number;
  readonly code: string;
  readonly details?: readonly ErrorEnvelopeDetail[];
  readonly headers?: Readonly<Record<string, string>>;
  readonly retryable?: boolean;
}

const COLLECTION = /^\/projects\/([^/]+)\/authoring\/reports\/([^/]+)\/shares$/;
const ONE = /^\/projects\/([^/]+)\/authoring\/reports\/([^/]+)\/shares\/([^/]+)$/;
const SHARED_PATH = '/shared-report';
const TOKEN_HEADER = 'X-Evidgate-Share-Token';
const PUBLIC_OPERATION = 'getSharedTestReport';
const DAY_MS = 86_400_000;
const DEFAULT_DAYS = 30;
const MAX_DAYS = 90;
const DEFAULT_PAGE = 20;
const LOADING_MS = 60_000;
const BASE64URL = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_';
// Built from parts so no source line reads as a real credential.
const TOKEN_PREFIX = ['evg', 'share', ''].join('_');
const LOOKUP_LENGTH = 12;
const SECRET_LENGTH = 43;

/** Answers of the anonymous route: never cached, never indexed, no referrer, no cookie. */
const PUBLIC_HEADERS: Readonly<Record<string, string>> = {
  'Cache-Control': 'no-store',
  'X-Robots-Tag': 'noindex',
  'Referrer-Policy': 'no-referrer',
};

const RETRY_AFTER_ONE = { 'Retry-After': '1' } as const;
const RETRY_AFTER_TWO = { 'Retry-After': '2' } as const;

const REFUSALS: Readonly<Record<string, Refusal>> = {
  forbidden: { status: 403, code: 'forbidden' },
  'project-scope-mismatch': { status: 403, code: 'project_scope_mismatch' },
  unauthorized: { status: 401, code: 'unauthenticated' },
  unauthenticated: { status: 401, code: 'unauthenticated' },
  'not-found': { status: 404, code: 'not_found' },
  'rate-limited': { status: 429, code: 'rate_limited', headers: RETRY_AFTER_ONE, retryable: true },
  'retry-after': { status: 429, code: 'rate_limited', headers: RETRY_AFTER_ONE, retryable: true },
  unavailable: { status: 503, code: 'unavailable', headers: RETRY_AFTER_TWO, retryable: true },
  error: { status: 503, code: 'unavailable', headers: RETRY_AFTER_TWO, retryable: true },
  'too-large': { status: 413, code: 'payload_too_large' },
  invalid: {
    status: 422,
    code: 'request_invalid',
    details: [{ path: '/expires_in_days', reason: 'out_of_range' }],
  },
  'invalid-cursor': {
    status: 422,
    code: 'request_invalid',
    details: [{ path: 'cursor', reason: 'invalid_cursor' }],
  },
  'invalid-limit': {
    status: 422,
    code: 'request_invalid',
    details: [{ path: 'limit', reason: 'out_of_range' }],
  },
};

/** The only refusals the anonymous route can answer; the rest would reveal a session it ignores. */
const PUBLIC_REFUSALS: Readonly<Record<string, true>> = {
  'not-found': true,
  'rate-limited': true,
  'retry-after': true,
  unavailable: true,
  error: true,
};

function randomBase64Url(length: number): string {
  const bytes = crypto.getRandomValues(new Uint8Array(length));
  return Array.from(bytes, (value) => BASE64URL.charAt(value & 63)).join('');
}

function tokenOf(lookup: string, secret: string): string {
  return TOKEN_PREFIX + lookup + '_' + secret;
}

/** A stable token with the production shape, for fixtures that must read the same on every load. */
function fixedToken(label: string): string {
  return tokenOf(
    label.padEnd(LOOKUP_LENGTH, '0').slice(0, LOOKUP_LENGTH),
    ('fixture' + label).repeat(SECRET_LENGTH).slice(0, SECRET_LENGTH),
  );
}

/** Reads the seeded report (the newest one) on every fresh load; never listed, never revoked. */
export const WELL_KNOWN_SHARE_TOKEN = fixedToken('wellknown');

/** The report the well-known token and the `statuses` scenario's links point at. */
export const WELL_KNOWN_SHARE_REPORT_ID = reportId(1);

/** Tokens of the three links the `statuses` scenario of `listTestReportShares` seeds. */
export const SEEDED_SHARE_TOKENS = {
  active: fixedToken('seedactive'),
  expired: fixedToken('seedexpired'),
  revoked: fixedToken('seedrevoked'),
} as const;

const SEEDED_SHARE_ID_PREFIX = 'b7170000-0000-4000-9000-';

function iso(ms: number): string {
  return new Date(ms).toISOString();
}

function statusOf(link: LinkRecord, now: number): TestReportShareDto['status'] {
  if (link.revokedAt !== null) return 'revoked';
  return link.expiresAt <= now ? 'expired' : 'active';
}

function shareRow(link: LinkRecord, now: number): TestReportShareDto {
  return {
    share_id: link.shareId,
    status: statusOf(link, now),
    created_at: iso(link.createdAt),
    expires_at: iso(link.expiresAt),
    revoked_at: link.revokedAt === null ? null : iso(link.revokedAt),
  };
}

/** The snapshot a token reads: the stored payload without which nodes or requirements were picked. */
function sharedSnapshot(detail: TestReportDetailDto, expiresAt: number): SharedTestReportDto {
  const scope: unknown = detail.payload['scope'];
  const payload: Record<string, unknown> = { ...detail.payload };
  if (typeof scope === 'object' && scope !== null && !Array.isArray(scope)) {
    payload['scope'] = Object.fromEntries(
      Object.entries(scope as Record<string, unknown>).filter(([name]) => name !== 'selected_ids'),
    );
  }
  return {
    scope_kind: detail.scope_kind,
    language: detail.language,
    created_at: detail.created_at,
    expires_at: iso(expiresAt),
    schema_version: detail.schema_version,
    sections: [...detail.sections],
    payload,
  };
}

function newestFirst(left: LinkRecord, right: LinkRecord): number {
  return right.createdAt - left.createdAt || right.sequence - left.sequence;
}

export class ReportSharesFixtureScenario {
  private readonly links = new Map<string, LinkRecord[]>();
  private readonly byToken = new Map<string, LinkRecord>();
  private wellKnownReport: TestReportDetailDto | undefined;
  private sequence = 0;

  constructor(
    private readonly reportOf: (project: string, report: string) => TestReportDetailDto | undefined,
  ) {}

  entry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    if (path === SHARED_PATH && request.method === 'GET') return this.read(request, variantFor);
    const one = ONE.exec(path);
    if (one?.[1] && one[2] && one[3] && request.method === 'DELETE') {
      return this.revoke(request, one[1], one[2], one[3], variantFor);
    }
    const collection = COLLECTION.exec(path);
    if (collection?.[1] && collection[2]) {
      if (request.method === 'GET') {
        return this.list(request, collection[1], collection[2], variantFor);
      }
      if (request.method === 'POST') {
        return this.create(request, collection[1], collection[2], variantFor);
      }
    }
    return undefined;
  }

  private failure(
    request: HttpRequest<unknown>,
    operation: string,
    refusal: Refusal,
  ): FixtureEntry {
    const requestId = request.headers.get('X-Request-Id') ?? newUuid();
    const details = refusal.details ?? [];
    return answer(
      operation,
      {
        error: {
          code: refusal.code,
          message: 'The share fixture request was refused.',
          request_id: requestId,
          retryable: refusal.retryable ?? false,
          ...(details.length === 0 ? {} : { details }),
        },
      },
      {
        status: refusal.status,
        headers: {
          'X-Request-Id': requestId,
          ...(operation === PUBLIC_OPERATION ? PUBLIC_HEADERS : {}),
          ...(refusal.headers ?? {}),
        },
      },
    );
  }

  private success(
    request: HttpRequest<unknown>,
    operation: string,
    body: unknown,
    options: { status?: number; loading?: boolean; headers?: Record<string, string> } = {},
  ): FixtureEntry {
    const requestId = request.headers.get('X-Request-Id') ?? newUuid();
    return answer(operation, body, {
      ...(options.status === undefined ? {} : { status: options.status }),
      latency: options.loading === true ? LOADING_MS : 0,
      headers: {
        'X-Request-Id': requestId,
        ...(operation === PUBLIC_OPERATION ? PUBLIC_HEADERS : {}),
        ...(options.headers ?? {}),
      },
    });
  }

  /**
   * The toggled variant of `operation`: an entry that settles the call before any state is touched
   * (a refusal, a corpus row or `501`), or `null` when the scenario answers it.
   */
  private selected(
    request: HttpRequest<unknown>,
    operation: string,
    variant: string,
    own: readonly string[] = [],
  ): { entry: FixtureEntry | null; loading: boolean } {
    const normalized = variant.replace(/_/g, '-');
    const refusal =
      operation === PUBLIC_OPERATION && PUBLIC_REFUSALS[normalized] !== true
        ? undefined
        : REFUSALS[normalized];
    if (refusal !== undefined) {
      return { entry: this.failure(request, operation, refusal), loading: false };
    }
    if (normalized === 'ok' || normalized === 'loading' || own.includes(normalized)) {
      return { entry: null, loading: normalized === 'loading' };
    }
    const entry =
      findFixtureEntry(operation, variant) ??
      this.failure(request, operation, { status: 501, code: 'fixture_not_found' });
    return { entry, loading: false };
  }

  private notFound(request: HttpRequest<unknown>, operation: string): FixtureEntry {
    return this.failure(request, operation, { status: 404, code: 'not_found' });
  }

  /** The links of one report; the `statuses` scenario seeds them when the report is first touched. */
  private linksOf(project: string, report: string, variantFor: VariantFor): LinkRecord[] {
    const key = project + '/' + report;
    const known = this.links.get(key);
    if (known !== undefined) return known;
    const created: LinkRecord[] = [];
    this.links.set(key, created);
    if (variantFor('listTestReportShares') === 'statuses') {
      this.seedStatuses(created, project, report);
    }
    return created;
  }

  private seedStatuses(target: LinkRecord[], project: string, report: string): void {
    const now = Date.now();
    const seeds: readonly {
      token: string;
      ageDays: number;
      lifeDays: number;
      revokedDays: number | null;
    }[] = [
      { token: SEEDED_SHARE_TOKENS.active, ageDays: 2, lifeDays: 30, revokedDays: null },
      { token: SEEDED_SHARE_TOKENS.expired, ageDays: 40, lifeDays: 30, revokedDays: null },
      // Expired and revoked at once: the list must still report `revoked`.
      { token: SEEDED_SHARE_TOKENS.revoked, ageDays: 20, lifeDays: 15, revokedDays: 5 },
    ];
    seeds.forEach((seed, index) => {
      const createdAt = now - seed.ageDays * DAY_MS;
      const link: LinkRecord = {
        shareId: SEEDED_SHARE_ID_PREFIX + (index + 1).toString(16).padStart(12, '0'),
        project,
        report,
        token: seed.token,
        createdAt,
        expiresAt: createdAt + seed.lifeDays * DAY_MS,
        sequence: ++this.sequence,
        revokedAt: seed.revokedDays === null ? null : now - seed.revokedDays * DAY_MS,
      };
      target.push(link);
      if (!this.byToken.has(link.token)) this.byToken.set(link.token, link);
    });
  }

  private limitOf(raw: string | null): number | null {
    if (raw === null || raw === '') return DEFAULT_PAGE;
    const value = Number(raw);
    return Number.isInteger(value) && value >= 1 && value <= 200 ? value : null;
  }

  private list(
    request: HttpRequest<unknown>,
    project: string,
    report: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const operation = 'listTestReportShares';
    const chosen = this.selected(request, operation, variantFor(operation), ['empty', 'statuses']);
    if (chosen.entry !== null) return chosen.entry;
    if (this.reportOf(project, report) === undefined) return this.notFound(request, operation);
    if (variantFor(operation).replace(/_/g, '-') === 'empty') {
      return this.success(request, operation, { items: [], next_cursor: null });
    }
    const limit = this.limitOf(queryParameter(request.urlWithParams, 'limit'));
    if (limit === null)
      return this.failure(request, operation, REFUSALS['invalid-limit'] as Refusal);
    const cursor = queryParameter(request.urlWithParams, 'cursor');
    if (cursor !== null && cursor !== '' && !cursor.startsWith('after:')) {
      return this.failure(request, operation, REFUSALS['invalid-cursor'] as Refusal);
    }
    const now = Date.now();
    const rows = [...this.linksOf(project, report, variantFor)]
      .sort(newestFirst)
      .map((link) => shareRow(link, now));
    const page = pageOf(rows, (row) => row.share_id, limit, cursor === '' ? null : cursor);
    return this.success(request, operation, page, { loading: chosen.loading });
  }

  private daysOf(request: HttpRequest<unknown>): number | null {
    const raw = objectBody(request)['expires_in_days'];
    if (raw === undefined) return DEFAULT_DAYS;
    return typeof raw === 'number' && Number.isInteger(raw) && raw >= 1 && raw <= MAX_DAYS
      ? raw
      : null;
  }

  private create(
    request: HttpRequest<unknown>,
    project: string,
    report: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const operation = 'createTestReportShare';
    const chosen = this.selected(request, operation, variantFor(operation));
    if (chosen.entry !== null) return chosen.entry;
    if (this.reportOf(project, report) === undefined) return this.notFound(request, operation);
    const days = this.daysOf(request);
    if (days === null) return this.failure(request, operation, REFUSALS['invalid'] as Refusal);
    const now = Date.now();
    const link: LinkRecord = {
      shareId: newUuid(),
      project,
      report,
      token: tokenOf(randomBase64Url(LOOKUP_LENGTH), randomBase64Url(SECRET_LENGTH)),
      createdAt: now,
      expiresAt: now + days * DAY_MS,
      sequence: ++this.sequence,
      revokedAt: null,
    };
    this.linksOf(project, report, variantFor).push(link);
    this.byToken.set(link.token, link);
    const body: TestReportShareCreatedDto = {
      share_id: link.shareId,
      token: link.token,
      created_at: iso(link.createdAt),
      expires_at: iso(link.expiresAt),
    };
    return this.success(request, operation, body, {
      status: 201,
      loading: chosen.loading,
      headers: { 'Cache-Control': 'no-store' },
    });
  }

  private revoke(
    request: HttpRequest<unknown>,
    project: string,
    report: string,
    shareId: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const operation = 'revokeTestReportShare';
    const chosen = this.selected(request, operation, variantFor(operation));
    if (chosen.entry !== null) return chosen.entry;
    if (this.reportOf(project, report) === undefined) return this.notFound(request, operation);
    const link = this.linksOf(project, report, variantFor).find((row) => row.shareId === shareId);
    if (link === undefined) return this.notFound(request, operation);
    link.revokedAt ??= Date.now();
    return this.success(request, operation, undefined, { status: 204, loading: chosen.loading });
  }

  private wellKnownSnapshot(): TestReportDetailDto | undefined {
    this.wellKnownReport ??= seedReports().find(
      (row) => row.report_id === WELL_KNOWN_SHARE_REPORT_ID,
    );
    return this.wellKnownReport;
  }

  /** The snapshot and expiry a token reads, or `undefined` for every token that must read nothing. */
  private resolve(token: string | null): SharedTestReportDto | undefined {
    if (token === null) return undefined;
    const now = Date.now();
    if (token === WELL_KNOWN_SHARE_TOKEN) {
      const detail = this.wellKnownSnapshot();
      return detail === undefined ? undefined : sharedSnapshot(detail, now + DEFAULT_DAYS * DAY_MS);
    }
    const link = this.byToken.get(token);
    if (link === undefined || statusOf(link, now) !== 'active') return undefined;
    const detail = this.reportOf(link.project, link.report);
    return detail === undefined ? undefined : sharedSnapshot(detail, link.expiresAt);
  }

  private read(request: HttpRequest<unknown>, variantFor: VariantFor): FixtureEntry {
    const chosen = this.selected(request, PUBLIC_OPERATION, variantFor(PUBLIC_OPERATION));
    if (chosen.entry !== null) return chosen.entry;
    const snapshot = this.resolve(request.headers.get(TOKEN_HEADER));
    if (snapshot === undefined) return this.notFound(request, PUBLIC_OPERATION);
    return this.success(request, PUBLIC_OPERATION, snapshot, { loading: chosen.loading });
  }
}
