import { HttpErrorResponse, HttpHeaders, HttpRequest, HttpResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import type { TestReportShareCreatedDto } from '@evidgate/sdk';
import { ReportsDataService } from '../data/reports-data.service';
import { isApiRequestError } from '../http/api-error';
import { FIXTURE_BACKEND } from './fixture-backend';
import { API_BASE_URL, rejectionOf, setupFixtureBackend } from './fixture-backend.test-support';
import { reportId } from './fixture-report-seed';
import {
  SEEDED_SHARE_TOKENS,
  WELL_KNOWN_SHARE_REPORT_ID,
  WELL_KNOWN_SHARE_TOKEN,
} from './fixture-report-shares';

const TOKEN_PATTERN = /^evg_share_[A-Za-z0-9_-]{12}_[A-Za-z0-9_-]{43}$/;
const PROJECT = 'p1';

async function apiErrorOf(promise: Promise<unknown>, status?: number) {
  const error = await rejectionOf(promise);
  if (!isApiRequestError(error)) throw new Error('expected an ApiRequestError');
  if (status !== undefined) expect(error.error.status).toBe(status);
  return error.error;
}

describe('report share fixture scenario', () => {
  afterEach(() => TestBed.resetTestingModule());

  function setup() {
    const harness = setupFixtureBackend();
    return { ...harness, reports: TestBed.inject(ReportsDataService) };
  }

  async function createdShare(reports: ReportsDataService, days?: number) {
    return reports.createShare(PROJECT, WELL_KNOWN_SHARE_REPORT_ID, {
      ...(days === undefined ? {} : { expires_in_days: days }),
    });
  }

  /** The anonymous route read at the backend seam, where the response headers are visible. */
  async function publicRead(
    headers: Record<string, string>,
  ): Promise<{ status: number; headers: HttpHeaders; body: unknown }> {
    const backend = TestBed.inject(FIXTURE_BACKEND);
    const request = new HttpRequest('GET', `${API_BASE_URL}/shared-report`, {
      headers: new HttpHeaders(headers),
    });
    try {
      const event = await firstValueFrom(backend.handle(request));
      const response = event as HttpResponse<unknown>;
      return { status: response.status, headers: response.headers, body: response.body };
    } catch (error: unknown) {
      if (!(error instanceof HttpErrorResponse)) throw error;
      return { status: error.status, headers: error.headers, body: error.error };
    }
  }

  it('creates a link with a runtime token and 30-day default expiry', async () => {
    const { reports, events } = setup();
    const created: TestReportShareCreatedDto = await createdShare(reports);
    expect(created.token).toMatch(TOKEN_PATTERN);
    expect(created.token.startsWith(['evg', 'share', ''].join('_'))).toBe(true);
    const days = (Date.parse(created.expires_at) - Date.parse(created.created_at)) / 86_400_000;
    expect(days).toBe(30);
    const answered = events.filter((event) => event instanceof HttpResponse).at(-1);
    expect(answered instanceof HttpResponse ? answered.status : 0).toBe(201);
    expect(answered instanceof HttpResponse ? answered.headers.get('Cache-Control') : null).toBe(
      'no-store',
    );
  });

  it('refuses an out-of-range expiry and accepts the 90-day maximum', async () => {
    const { reports } = setup();
    await apiErrorOf(createdShare(reports, 91), 422);
    await apiErrorOf(createdShare(reports, 0), 422);
    const accepted = await createdShare(reports, 90);
    const days = (Date.parse(accepted.expires_at) - Date.parse(accepted.created_at)) / 86_400_000;
    expect(days).toBe(90);
  });

  it('lists links newest first in keyset pages and starts with no links', async () => {
    const { reports } = setup();
    const empty = await reports.listShares(PROJECT, WELL_KNOWN_SHARE_REPORT_ID);
    expect(empty).toEqual({ items: [], next_cursor: null });

    const older = await createdShare(reports);
    const newer = await createdShare(reports);
    const page = await reports.listShares(PROJECT, WELL_KNOWN_SHARE_REPORT_ID, { limit: 1 });
    expect(page.items.map((row) => row.share_id)).toEqual([newer.share_id]);
    expect(page.next_cursor).toBe('after:' + newer.share_id);
    const second = await reports.listShares(PROJECT, WELL_KNOWN_SHARE_REPORT_ID, {
      limit: 1,
      ...(page.next_cursor === null ? {} : { cursor: page.next_cursor }),
    });
    expect(second.items.map((row) => row.share_id)).toEqual([older.share_id]);
    expect(second.items[0]?.status).toBe('active');
    expect(second.next_cursor).toBeNull();
  });

  it('revokes a link once and answers 204 on a repeat without a second revocation time', async () => {
    const { reports, events } = setup();
    const created = await createdShare(reports);
    await reports.revokeShare(PROJECT, WELL_KNOWN_SHARE_REPORT_ID, created.share_id);
    const revoked = await reports.listShares(PROJECT, WELL_KNOWN_SHARE_REPORT_ID);
    const firstRevokedAt = revoked.items[0]?.revoked_at;
    expect(revoked.items[0]?.status).toBe('revoked');
    expect(firstRevokedAt).not.toBeNull();

    await reports.revokeShare(PROJECT, WELL_KNOWN_SHARE_REPORT_ID, created.share_id);
    const again = await reports.listShares(PROJECT, WELL_KNOWN_SHARE_REPORT_ID);
    expect(again.items[0]?.revoked_at).toBe(firstRevokedAt);
    const statuses = events
      .filter((event): event is HttpResponse<unknown> => event instanceof HttpResponse)
      .map((event) => event.status);
    expect(statuses.filter((status) => status === 204)).toHaveLength(2);

    await apiErrorOf(
      reports.revokeShare(
        PROJECT,
        WELL_KNOWN_SHARE_REPORT_ID,
        'b7170000-0000-4000-9000-ffffffffffff',
      ),
      404,
    );
  });

  it('reads an active link as the frozen snapshot without selected ids or internal ids', async () => {
    const { reports } = setup();
    const created = await createdShare(reports);
    const shared = await reports.readShared(created.token);
    expect(shared.scope_kind).toBe('requirements');
    expect(shared.language).toBe('vi');
    expect(shared.expires_at).toBe(created.expires_at);
    expect(shared.schema_version).toBe(1);
    const scope = shared.payload['scope'] as Record<string, unknown>;
    expect(scope['kind']).toBe('requirements');
    expect('selected_ids' in scope).toBe(false);
    const serialized = JSON.stringify(shared);
    expect(serialized).not.toContain(reportId(1));
    expect(serialized).not.toContain('report_id');
    expect(serialized).not.toContain('job_id');

    const response = await publicRead({ 'X-Evidgate-Share-Token': created.token });
    expect(response.status).toBe(200);
    expect(response.headers.get('Cache-Control')).toBe('no-store');
    expect(response.headers.get('X-Robots-Tag')).toBe('noindex');
    expect(response.headers.get('Referrer-Policy')).toBe('no-referrer');
    expect(response.headers.has('Set-Cookie')).toBe(false);
  });

  it('reads the seeded report with the well-known token even on a fresh backend', async () => {
    const { reports } = setup();
    expect(WELL_KNOWN_SHARE_TOKEN).toMatch(TOKEN_PATTERN);
    const shared = await reports.readShared(WELL_KNOWN_SHARE_TOKEN);
    expect(shared.scope_kind).toBe('requirements');
    expect(shared.language).toBe('vi');
    expect(shared.created_at).toBe('2026-11-20T09:40:00.000Z');
    expect((shared.payload['scope'] as Record<string, unknown>)['selected_ids']).toBeUndefined();
  });

  it('answers the same 404 for unknown, revoked, expired, malformed and missing tokens', async () => {
    const { reports, toggles } = setup();
    const created = await createdShare(reports);
    await reports.revokeShare(PROJECT, WELL_KNOWN_SHARE_REPORT_ID, created.share_id);
    toggles.setVariant('listTestReportShares', 'statuses');
    await reports.listShares(PROJECT, WELL_KNOWN_SHARE_REPORT_ID);

    const requestId = 'b7160000-0000-4000-8000-000000000999';
    const cases: Record<string, Record<string, string>> = {
      unknown: { 'X-Evidgate-Share-Token': 'evg_share_unknown00000_' + 'a'.repeat(43) },
      revoked: { 'X-Evidgate-Share-Token': created.token },
      expired: { 'X-Evidgate-Share-Token': SEEDED_SHARE_TOKENS.expired },
      malformed: { 'X-Evidgate-Share-Token': 'not-a-token' },
      missing: {},
      'session-cookie': { Cookie: '__Host-evidgate_session=session', Authorization: 'Bearer x' },
    };
    const answers = await Promise.all(
      Object.values(cases).map((headers) => publicRead({ ...headers, 'X-Request-Id': requestId })),
    );
    for (const answer of answers) {
      expect(answer.status).toBe(404);
      expect(answer.body).toMatchObject({ error: { code: 'not_found', request_id: requestId } });
      expect(answer.headers.get('Cache-Control')).toBe('no-store');
      expect(answer.headers.get('X-Robots-Tag')).toBe('noindex');
      expect(answer.headers.get('Referrer-Policy')).toBe('no-referrer');
      expect(answer.headers.has('Set-Cookie')).toBe(false);
    }
    expect(answers.map((answer) => answer.body)).toEqual(answers.map(() => answers[0]?.body));
    await apiErrorOf(reports.readShared('not-a-token'), 404);
  });

  it('ignores a session cookie on an active public read', async () => {
    const { reports } = setup();
    const created = await createdShare(reports);
    const plain = await publicRead({ 'X-Evidgate-Share-Token': created.token });
    const withSession = await publicRead({
      'X-Evidgate-Share-Token': created.token,
      Cookie: '__Host-evidgate_session=session',
      Authorization: 'Bearer session',
    });
    expect(plain.status).toBe(200);
    expect(withSession.status).toBe(200);
    expect(withSession.body).toEqual(plain.body);
    expect(withSession.headers.has('Set-Cookie')).toBe(false);
  });

  it('seeds one active, one expired and one revoked link in the statuses scenario', async () => {
    const { reports, toggles } = setup();
    toggles.setVariant('listTestReportShares', 'statuses');
    const page = await reports.listShares(PROJECT, WELL_KNOWN_SHARE_REPORT_ID);
    expect(page.items.map((row) => row.status)).toEqual(['active', 'revoked', 'expired']);
    expect(page.items[1]?.revoked_at).not.toBeNull();
    expect(page.items[2]?.revoked_at).toBeNull();

    const active = await publicRead({ 'X-Evidgate-Share-Token': SEEDED_SHARE_TOKENS.active });
    expect(active.status).toBe(200);
    const revoked = await publicRead({ 'X-Evidgate-Share-Token': SEEDED_SHARE_TOKENS.revoked });
    expect(revoked.status).toBe(404);
    const expired = await publicRead({ 'X-Evidgate-Share-Token': SEEDED_SHARE_TOKENS.expired });
    expect(expired.status).toBe(404);

    const activeId = page.items[0]?.share_id ?? '';
    await reports.revokeShare(PROJECT, WELL_KNOWN_SHARE_REPORT_ID, activeId);
    const afterRevoke = await publicRead({
      'X-Evidgate-Share-Token': SEEDED_SHARE_TOKENS.active,
    });
    expect(afterRevoke.status).toBe(404);
  });

  it('refuses authoring share calls on the forbidden variant, with a positive control', async () => {
    const { reports, toggles } = setup();
    toggles.setVariant('createTestReportShare', 'forbidden');
    await apiErrorOf(createdShare(reports), 403);
    toggles.setVariant('createTestReportShare', 'ok');
    const created = await createdShare(reports);

    toggles.setVariant('listTestReportShares', 'forbidden');
    await apiErrorOf(reports.listShares(PROJECT, WELL_KNOWN_SHARE_REPORT_ID), 403);
    toggles.setVariant('listTestReportShares', 'ok');
    const listed = await reports.listShares(PROJECT, WELL_KNOWN_SHARE_REPORT_ID);
    expect(listed.items.map((row) => row.share_id)).toContain(created.share_id);
  });

  it('rate limits the public route with the same privacy headers on the refusal', async () => {
    const { reports, toggles } = setup();
    const created = await createdShare(reports);
    toggles.setVariant('getSharedTestReport', 'rate-limited');
    const limited = await publicRead({ 'X-Evidgate-Share-Token': created.token });
    expect(limited.status).toBe(429);
    expect(limited.headers.get('Retry-After')).toBe('1');
    expect(limited.headers.get('Cache-Control')).toBe('no-store');
    expect(limited.headers.get('X-Robots-Tag')).toBe('noindex');
    expect(limited.headers.get('Referrer-Policy')).toBe('no-referrer');
    toggles.setVariant('getSharedTestReport', 'ok');
    const control = await publicRead({ 'X-Evidgate-Share-Token': created.token });
    expect(control.status).toBe(200);
  });
});
