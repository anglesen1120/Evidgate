import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { RequirementDetailDto } from '@evidgate/sdk';
import { provideApi } from '../http/api-client';
import { API_BASE_PATH } from '../http/api-origin';
import { isApiRequestError } from '../http/api-error';
import { JSON_HEADERS, takeRequest } from '../../shared/testing/http-data.testing';
import { RequirementConflict, RequirementsDataService } from './requirements-data.service';

const baseUrl = location.origin + API_BASE_PATH;
const listUrl = baseUrl + '/projects/p1/authoring/requirements';
const oneUrl = listUrl + '/r1';

const detail: RequirementDetailDto = {
  requirement_id: 'r1',
  kind: 'user_story',
  title: 'Pay by card',
  external_ref: null,
  feature_node_id: null,
  parent_requirement_id: null,
  head_version_no: 2,
  version: 5,
  created_at: '2026-11-01T12:00:00Z',
  updated_at: '2026-11-02T12:00:00Z',
  body: 'Body',
  content_hash: 'sha256:' + '1'.repeat(64),
  head_version_id: 'v2',
  deleted_at: null,
};

function envelope(code: string) {
  return JSON.stringify({
    error: {
      code,
      message: 'Refused',
      request_id: '018f0000-0000-7000-8000-00000000b441',
      retryable: false,
      details: [],
    },
  });
}

/** Exact match on the path: the SDK appends the query only where the operation accepts one. */
function at(urlPart: string) {
  return (request: { url: string }) =>
    request.url === urlPart || request.url.startsWith(urlPart + '?');
}

describe('RequirementsDataService', () => {
  let http: HttpTestingController;
  let data: RequirementsDataService;
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideApi(baseUrl),
        provideHttpClientTesting(),
        provideZonelessChangeDetection(),
        { provide: PlatformLocation, useClass: BrowserPlatformLocation },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    data = TestBed.inject(RequirementsDataService);
  });
  afterEach(() => {
    http.verify();
    TestBed.resetTestingModule();
  });

  it('lists with the cursor and limit as query parameters', async () => {
    const read = data.listRequirements('p1', { cursor: 'after:r0', limit: 20 });
    const request = await takeRequest(http, at(listUrl));
    expect(request.request.method).toBe('GET');
    expect(request.request.urlWithParams).toContain('cursor=after%3Ar0');
    expect(request.request.urlWithParams).toContain('limit=20');
    request.flush(JSON.stringify({ items: [], next_cursor: null }), { headers: JSON_HEADERS });
    expect(await read).toEqual({ items: [], next_cursor: null });
  });

  it('reads a requirement with the quoted ETag the next write sends back', async () => {
    const read = data.getRequirement('p1', 'r1');
    (await takeRequest(http, at(oneUrl))).flush(JSON.stringify(detail), {
      headers: { ...JSON_HEADERS, ETag: '"5"' },
    });
    const head = await read;
    expect(head.view.requirement_id).toBe('r1');
    expect(head.etag).toBe('"5"');
  });

  it('refuses a read that carries no ETag, because it could not be saved against', async () => {
    const read = data.getRequirement('p1', 'r1').catch((error: unknown) => error);
    (await takeRequest(http, at(oneUrl))).flush(JSON.stringify(detail), { headers: JSON_HEADERS });
    const failure = await read;
    expect(isApiRequestError(failure)).toBe(true);
    expect(isApiRequestError(failure) && failure.error.code).toBe('requirement_etag_missing');
  });

  it('creates under an Idempotency-Key and no If-Match', async () => {
    const created = data.createRequirement(
      'p1',
      { kind: 'epic', title: 'Checkout' },
      'intent-create',
    );
    const request = await takeRequest(http, at(listUrl));
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('Idempotency-Key')).toBe('intent-create');
    expect(request.request.headers.has('If-Match')).toBe(false);
    expect(JSON.parse(request.request.body as string)).toEqual({ kind: 'epic', title: 'Checkout' });
    const answer = {
      requirement_id: 'r2',
      version_id: 'v1',
      version_no: 1,
      version: 1,
      content_hash: 'sha256:' + '2'.repeat(64),
    };
    request.flush(JSON.stringify(answer), {
      status: 201,
      statusText: 'Created',
      headers: JSON_HEADERS,
    });
    expect((await created).requirement_id).toBe('r2');
  });

  it('edits under If-Match and the intent key', async () => {
    const saved = data.updateRequirement('p1', 'r1', { title: 'Pay' }, '"5"', 'intent-edit');
    const request = await takeRequest(http, at(oneUrl));
    expect(request.request.method).toBe('PATCH');
    expect(request.request.headers.get('If-Match')).toBe('"5"');
    expect(request.request.headers.get('Idempotency-Key')).toBe('intent-edit');
    expect(JSON.parse(request.request.body as string)).toEqual({ title: 'Pay' });
    request.flush(
      JSON.stringify({
        requirement_id: 'r1',
        version_id: 'v3',
        version_no: 3,
        version: 6,
        content_hash: 'sha256:' + '3'.repeat(64),
      }),
      { headers: JSON_HEADERS },
    );
    expect((await saved).version).toBe(6);
  });

  it('answers a stale edit with the freshly read head, and keeps the refusal', async () => {
    const saved = data
      .updateRequirement('p1', 'r1', { title: 'Mine' }, '"4"', 'intent-stale')
      .catch((error: unknown) => error);
    (await takeRequest(http, at(oneUrl))).flush(envelope('precondition_failed'), {
      status: 412,
      statusText: 'Precondition Failed',
      headers: JSON_HEADERS,
    });
    const reload = await takeRequest(http, at(oneUrl));
    expect(reload.request.method).toBe('GET');
    reload.flush(JSON.stringify({ ...detail, title: 'Theirs' }), {
      headers: { ...JSON_HEADERS, ETag: '"5"' },
    });
    const conflict = await saved;
    expect(conflict).toBeInstanceOf(RequirementConflict);
    expect(conflict instanceof RequirementConflict && conflict.current?.view.title).toBe('Theirs');
    expect(conflict instanceof RequirementConflict && conflict.current?.etag).toBe('"5"');
    expect(conflict instanceof RequirementConflict && conflict.error.status).toBe(412);
  });

  it('still reports a stale edit when the head cannot be read afterwards', async () => {
    const saved = data
      .updateRequirement('p1', 'r1', { title: 'Mine' }, '"4"', 'intent-stale-2')
      .catch((error: unknown) => error);
    (await takeRequest(http, at(oneUrl))).flush(envelope('precondition_failed'), {
      status: 412,
      statusText: 'Precondition Failed',
      headers: JSON_HEADERS,
    });
    (await takeRequest(http, at(oneUrl))).flush(envelope('not_found'), {
      status: 404,
      statusText: 'Not Found',
      headers: JSON_HEADERS,
    });
    const conflict = await saved;
    expect(conflict).toBeInstanceOf(RequirementConflict);
    expect(conflict instanceof RequirementConflict && conflict.current).toBeNull();
  });

  it('passes every other failure through without a second read', async () => {
    const saved = data
      .updateRequirement('p1', 'r1', { title: 'Mine' }, '"5"', 'intent-422')
      .catch((error: unknown) => error);
    (await takeRequest(http, at(oneUrl))).flush(envelope('request_invalid'), {
      status: 422,
      statusText: 'Unprocessable Entity',
      headers: JSON_HEADERS,
    });
    const failure = await saved;
    expect(failure).not.toBeInstanceOf(RequirementConflict);
    expect(isApiRequestError(failure) && failure.error.code).toBe('request_invalid');
  });

  it('removes under If-Match and the intent key', async () => {
    const removed = data.deleteRequirement('p1', 'r1', '"5"', 'intent-remove');
    const request = await takeRequest(http, at(oneUrl));
    expect(request.request.method).toBe('DELETE');
    expect(request.request.headers.get('If-Match')).toBe('"5"');
    expect(request.request.headers.get('Idempotency-Key')).toBe('intent-remove');
    request.flush('', { status: 204, statusText: 'No Content' });
    await removed;
  });

  it('restores a version under If-Match, with its reason', async () => {
    const restored = data.restoreRequirement(
      'p1',
      'r1',
      { version_id: 'v1', reason: 'Back to the agreed wording' },
      '"5"',
      'intent-restore',
    );
    const request = await takeRequest(http, at(oneUrl + '/restore'));
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('If-Match')).toBe('"5"');
    expect(request.request.headers.get('Idempotency-Key')).toBe('intent-restore');
    expect(JSON.parse(request.request.body as string)).toEqual({
      version_id: 'v1',
      reason: 'Back to the agreed wording',
    });
    request.flush(
      JSON.stringify({
        requirement_id: 'r1',
        version_id: 'v3',
        version_no: 3,
        version: 6,
        content_hash: 'sha256:' + '1'.repeat(64),
      }),
      { headers: JSON_HEADERS },
    );
    expect((await restored).version_no).toBe(3);
  });

  it('pages the history and the coverage cases by their own cursors', async () => {
    const history = data.listRequirementVersions('p1', 'r1', { cursor: 'after:v2', limit: 50 });
    const versions = await takeRequest(http, at(oneUrl + '/versions'));
    expect(versions.request.urlWithParams).toContain('cursor=after%3Av2');
    versions.flush(JSON.stringify({ items: [], next_cursor: null }), { headers: JSON_HEADERS });
    await history;
    const coverage = data.getRequirementCoverage('p1', 'r1', { after_code: 'TC-003', limit: 25 });
    const cases = await takeRequest(http, at(oneUrl + '/coverage'));
    expect(cases.request.urlWithParams).toContain('after_code=TC-003');
    expect(cases.request.urlWithParams).not.toContain('cursor=');
    cases.flush(
      JSON.stringify({
        requirement_id: 'r1',
        head_version_id: 'v2',
        head_version_no: 2,
        linked_case_count: 0,
        approved_case_count: 0,
        link_count: 0,
        stale_link_count: 0,
        result_source_available: true,
        result_counts: {
          total: 0,
          passed: 0,
          failed: 0,
          blocked: 0,
          skipped: 0,
          not_executed: 0,
        },
        targets: [],
        targets_truncated: false,
        cases: [],
        next_code: null,
      }),
      { headers: JSON_HEADERS },
    );
    expect((await coverage).next_code).toBeNull();
  });

  it('links and unlinks under an Idempotency-Key and no If-Match', async () => {
    const linked = data.createRequirementLink(
      'p1',
      'r1',
      { manual_test_case_id: 'c1', expected_version_id: 'v2' },
      'intent-link',
    );
    const link = await takeRequest(http, at(oneUrl + '/links'));
    expect(link.request.method).toBe('POST');
    expect(link.request.headers.get('Idempotency-Key')).toBe('intent-link');
    expect(link.request.headers.has('If-Match')).toBe(false);
    link.flush(
      JSON.stringify({
        link_id: 'l1',
        requirement_id: 'r1',
        version_id: 'v2',
        version_no: 2,
        checklist_item_id: null,
        manual_test_case_id: 'c1',
        changed: true,
      }),
      { status: 201, statusText: 'Created', headers: JSON_HEADERS },
    );
    expect((await linked).changed).toBe(true);

    const unlinked = data.deleteRequirementLink('p1', 'r1', 'l1', 'intent-unlink');
    const removal = await takeRequest(http, at(oneUrl + '/links/l1'));
    expect(removal.request.method).toBe('DELETE');
    expect(removal.request.headers.get('Idempotency-Key')).toBe('intent-unlink');
    expect(removal.request.headers.has('If-Match')).toBe(false);
    removal.flush('', { status: 204, statusText: 'No Content' });
    await unlinked;
  });
});
