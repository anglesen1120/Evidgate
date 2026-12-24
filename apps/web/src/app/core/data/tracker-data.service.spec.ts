import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { HttpHeaders } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { TrackerImportRequest, TrackerSyncStatusDto } from '@evidgate/sdk';
import { provideApi } from '../http/api-client';
import { API_BASE_PATH } from '../http/api-origin';
import { JSON_HEADERS, takeRequest } from '../../shared/testing/http-data.testing';
import {
  TrackerDataService,
  TrackerRequestError,
  trackerRefusalOf,
  type TrackerRefusalKind,
} from './tracker-data.service';

const baseUrl = location.origin + API_BASE_PATH;
const connectionsUrl = baseUrl + '/projects/p1/tracker-connections';
const connectionId = '018f0000-0000-7000-8000-0000000013f1';
const connectionUrl = connectionsUrl + '/' + connectionId;
const authorizeUrl = connectionsUrl + '/jira_cloud/authorize';
const syncUrl = connectionUrl + '/sync';

function at(urlPart: string) {
  return (request: { url: string }) =>
    request.url === urlPart || request.url.startsWith(urlPart + '?');
}

function envelope(code: string, details: unknown[] = []) {
  return JSON.stringify({
    error: {
      code,
      message: 'Refused',
      request_id: '018f0000-0000-7000-8000-00000000b501',
      retryable: false,
      details,
    },
  });
}

const SYNC_STATUS: TrackerSyncStatusDto = {
  state: 'queued',
  trigger: 'manual',
  next_sync_at: null,
  last_finished_at: null,
  last_completed_at: null,
  last_outcome: null,
  last_reason: null,
  last_counts: {
    read: 0,
    created: 0,
    updated: 0,
    unchanged: 0,
    items_only: 0,
    skipped: 0,
    removed: 0,
  },
};

const IMPORT_BODY: TrackerImportRequest = {
  resource_id: 'jira-site-1',
  query: 'project = PAY',
};

describe('TrackerDataService', () => {
  let http: HttpTestingController;
  let service: TrackerDataService;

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
    service = TestBed.inject(TrackerDataService);
  });

  afterEach(() => {
    http.verify();
    TestBed.resetTestingModule();
  });

  it('lists the tracker connections', async () => {
    const read = service.listConnections('p1');
    const request = await takeRequest(http, at(connectionsUrl));
    expect(request.request.method).toBe('GET');
    const body = { items: [] };
    request.flush(JSON.stringify(body), { headers: JSON_HEADERS });
    expect(await read).toEqual(body);
  });

  it('authorizes without an Idempotency-Key and allowlists the returned consent URL', async () => {
    const allowed = 'https://auth.atlassian.com/authorize?state=abc&response_type=code';
    const read = service.authorize('p1', 'jira_cloud');
    const request = await takeRequest(http, at(authorizeUrl));
    expect(request.request.method).toBe('POST');
    request.flush(
      JSON.stringify({ authorization_url: allowed, expires_at: '2026-12-22T10:00:00Z' }),
      {
        headers: JSON_HEADERS,
      },
    );
    expect(await read).toEqual({
      authorizationUrl: allowed,
      expiresAt: '2026-12-22T10:00:00Z',
    });

    const refused = service.authorize('p1', 'jira_cloud');
    const second = await takeRequest(http, at(authorizeUrl));
    second.flush(
      JSON.stringify({
        authorization_url: 'https://auth.atlassian.com.evil.test/authorize',
        expires_at: '2026-12-22T10:00:00Z',
      }),
      { headers: JSON_HEADERS },
    );
    expect((await refused).authorizationUrl).toBeNull();
  });

  it('disconnects under the Idempotency-Key and resolves on 204', async () => {
    const done = service.disconnect('p1', connectionId, 'intent-1');
    const request = await takeRequest(http, at(connectionUrl));
    expect(request.request.method).toBe('DELETE');
    expect(request.request.headers.get('Idempotency-Key')).toBe('intent-1');
    request.flush(null, { status: 204, statusText: 'No Content' });
    await expect(done).resolves.toBeUndefined();
  });

  it('lists resources, previews and imports with the body sent verbatim', async () => {
    const resources = service.listResources('p1', connectionId);
    const resourcesRequest = await takeRequest(http, at(connectionUrl + '/resources'));
    expect(resourcesRequest.request.method).toBe('GET');
    const offered = { resources: [{ id: 'jira-site-1', name: 'Site' }] };
    resourcesRequest.flush(JSON.stringify(offered), { headers: JSON_HEADERS });
    expect(await resources).toEqual(offered);

    const preview = service.previewImport('p1', connectionId, IMPORT_BODY);
    const previewRequest = await takeRequest(http, at(connectionUrl + '/import-preview'));
    expect(previewRequest.request.method).toBe('POST');
    expect(JSON.parse(previewRequest.request.body as string)).toEqual(IMPORT_BODY);
    const page = { items: [], next_cursor: 'preview:4' };
    previewRequest.flush(JSON.stringify(page), { headers: JSON_HEADERS });
    expect(await preview).toEqual(page);

    const imported = service.importIssues('p1', connectionId, IMPORT_BODY);
    const importRequest = await takeRequest(http, at(connectionUrl + '/import'));
    expect(importRequest.request.method).toBe('POST');
    expect(JSON.parse(importRequest.request.body as string)).toEqual(IMPORT_BODY);
    const result = {
      issues_read: 4,
      requirements_created: 2,
      requirements_updated: 0,
      issues_unchanged: 0,
      tracker_items: 2,
      skipped: 0,
      parents_unresolved: 0,
      partial: true,
      next_cursor: 'import:4',
      stop_reason: 'item_cap',
    };
    importRequest.flush(JSON.stringify(result), { headers: JSON_HEADERS });
    expect(await imported).toEqual(result);
  });

  it('keeps resource listing, preview and import open past the 30 s transport deadline', async () => {
    async function nextRequest(urlPart: string) {
      for (let attempt = 0; attempt < 50; attempt += 1) {
        const [request] = http.match(at(urlPart));
        if (request !== undefined) return request;
        await Promise.resolve();
      }
      throw new Error(`No request issued for ${urlPart}`);
    }
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    try {
      const resources = service.listResources('p1', connectionId);
      const resourcesRequest = await nextRequest(connectionUrl + '/resources');
      await vi.advanceTimersByTimeAsync(31_000);
      const offered = { resources: [{ id: 'jira-site-1', name: 'Site' }] };
      resourcesRequest.flush(JSON.stringify(offered), { headers: JSON_HEADERS });
      expect(await resources).toEqual(offered);

      const preview = service.previewImport('p1', connectionId, IMPORT_BODY);
      const previewRequest = await nextRequest(connectionUrl + '/import-preview');
      await vi.advanceTimersByTimeAsync(31_000);
      const page = { items: [], next_cursor: null };
      previewRequest.flush(JSON.stringify(page), { headers: JSON_HEADERS });
      expect(await preview).toEqual(page);

      const imported = service.importIssues('p1', connectionId, IMPORT_BODY);
      const importRequest = await nextRequest(connectionUrl + '/import');
      await vi.advanceTimersByTimeAsync(31_000);
      const result = {
        issues_read: 2,
        requirements_created: 1,
        requirements_updated: 0,
        issues_unchanged: 0,
        tracker_items: 1,
        skipped: 0,
        parents_unresolved: 0,
        partial: true,
        next_cursor: 'import:2',
        stop_reason: 'deadline',
      };
      importRequest.flush(JSON.stringify(result), { headers: JSON_HEADERS });
      expect(await imported).toEqual(result);
    } finally {
      vi.useRealTimers();
    }
  });

  it('requests a sync under the Idempotency-Key and reads its status', async () => {
    const requested = service.requestSync('p1', connectionId, 'intent-sync');
    const post = await takeRequest(http, at(syncUrl));
    expect(post.request.method).toBe('POST');
    expect(post.request.headers.get('Idempotency-Key')).toBe('intent-sync');
    post.flush(JSON.stringify(SYNC_STATUS), {
      status: 202,
      statusText: 'Accepted',
      headers: JSON_HEADERS,
    });
    expect(await requested).toEqual(SYNC_STATUS);

    const read = service.getSyncStatus('p1', connectionId);
    const get = await takeRequest(http, at(syncUrl));
    expect(get.request.method).toBe('GET');
    get.flush(JSON.stringify(SYNC_STATUS), { headers: JSON_HEADERS });
    expect(await read).toEqual(SYNC_STATUS);
  });

  it.each<[number, string, unknown[], Record<string, string>, TrackerRefusalKind, number | null]>([
    [401, 'unauthenticated', [], {}, 'session_expired', null],
    [403, 'forbidden', [], {}, 'forbidden', null],
    [403, 'csrf_failed', [], {}, 'forbidden', null],
    [404, 'not_found', [], {}, 'not_found', null],
    [409, 'tracker_provider_unavailable', [], {}, 'provider_unavailable', null],
    [409, 'tracker_connection_exists', [], {}, 'connection_exists', null],
    [409, 'tracker_reauth_required', [], {}, 'reauth_required', null],
    [409, 'conflict', [], {}, 'other', null],
    [
      422,
      'request_invalid',
      [{ path: '/selection', reason: 'selection_required' }],
      {},
      'selection_required',
      null,
    ],
    [
      422,
      'request_invalid',
      [{ path: '/resource_id', reason: 'not_offered' }],
      {},
      'not_offered',
      null,
    ],
    [
      422,
      'request_invalid',
      [{ path: '/query', reason: 'invalid_filter' }],
      {},
      'invalid_filter',
      null,
    ],
    [422, 'request_invalid', [], {}, 'invalid_filter', null],
    [413, 'payload_too_large', [], {}, 'too_large', null],
    [429, 'rate_limited', [], { 'Retry-After': '7' }, 'throttled', 7],
    [429, 'rate_limited', [], {}, 'throttled', null],
    [503, 'unavailable', [], { 'Retry-After': '2' }, 'unavailable', 2],
  ])(
    'classifies %i %s into %s',
    async (status, code, details, headers, kind, retryAfterSeconds) => {
      const call = service.listConnections('p1');
      const request = await takeRequest(http, at(connectionsUrl));
      request.flush(envelope(code, details), {
        status,
        statusText: 'Refused',
        headers: new HttpHeaders({ ...JSON_HEADERS, ...headers }),
      });
      const error: unknown = await call.then(
        () => {
          throw new Error('expected the call to reject');
        },
        (reason: unknown) => reason,
      );
      expect(error).toBeInstanceOf(TrackerRequestError);
      const refusal = trackerRefusalOf(error);
      expect(refusal).toEqual({ kind, retryAfterSeconds });
    },
  );

  it('does not classify a value that is not an API refusal', () => {
    expect(trackerRefusalOf(new Error('bug'))).toBeNull();
  });

  it('authorizes a write consent under the connection path and allowlists the URL per provider', async () => {
    const allowed = 'https://linear.app/oauth/authorize?state=abc';
    const read = service.authorizeWrite('p1', connectionId, 'linear');
    const request = await takeRequest(http, at(connectionUrl + '/write-consent'));
    expect(request.request.method).toBe('POST');
    request.flush(
      JSON.stringify({ authorization_url: allowed, expires_at: '2026-12-24T10:00:00Z' }),
      { headers: JSON_HEADERS },
    );
    expect(await read).toEqual({
      authorizationUrl: allowed,
      expiresAt: '2026-12-24T10:00:00Z',
    });

    const foreign = service.authorizeWrite('p1', connectionId, 'linear');
    const second = await takeRequest(http, at(connectionUrl + '/write-consent'));
    second.flush(
      JSON.stringify({
        authorization_url: 'https://auth.atlassian.com/authorize?state=abc',
        expires_at: '2026-12-24T10:00:00Z',
      }),
      { headers: JSON_HEADERS },
    );
    expect((await foreign).authorizationUrl).toBeNull();
  });

  it('withdraws the write consent under the Idempotency-Key and resolves on 204', async () => {
    const done = service.withdrawWrite('p1', connectionId, 'intent-w1');
    const request = await takeRequest(http, at(connectionUrl + '/write-consent'));
    expect(request.request.method).toBe('DELETE');
    expect(request.request.headers.get('Idempotency-Key')).toBe('intent-w1');
    request.flush(null, { status: 204, statusText: 'No Content' });
    await expect(done).resolves.toBeUndefined();
  });
});
