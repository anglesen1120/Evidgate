// The filing routes and the closed refusal classification: every server code the dialog words
// maps to its member, an unknown code keeps only the request id, and the issue URL lookup falls
// back to null whenever it cannot prove a server-checked https URL.
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideApi } from '../http/api-client';
import { API_BASE_PATH } from '../http/api-origin';
import type { ApiError } from '../http/api-error';
import { JSON_HEADERS, takeRequest } from '../../shared/testing/http-data.testing';
import {
  classifyFilingRefusal,
  dropsFilingData,
  filingRefusalOf,
  type FilingRefusalKind,
} from './tracker-filing-refusal';
import {
  TrackerFilingDataService,
  TrackerFilingError,
  usableIssueUrl,
} from './tracker-filing-data.service';

const baseUrl = location.origin + API_BASE_PATH;
const issuesUrl = baseUrl + '/projects/p1/tracker/issues';
const previewUrl = issuesUrl + '/preview';
const operationId = 'op-1';

function apiError(over: Partial<ApiError>): ApiError {
  return {
    kind: 'conflict',
    status: 409,
    code: 'x',
    message: 'm',
    requestId: 'req-7',
    retryable: false,
    details: [],
    retryAfterSeconds: null,
    ...over,
  };
}

function envelope(code: string, reason?: string): string {
  return JSON.stringify({
    error: {
      code,
      message: 'Refused',
      request_id: 'req-9',
      retryable: false,
      details: reason ? [{ reason }] : [],
    },
  });
}

function at(urlPart: string) {
  return (request: { url: string }) =>
    request.url === urlPart || request.url.startsWith(urlPart + '?');
}

describe('filing refusal classification', () => {
  const kind = (over: Partial<ApiError>): FilingRefusalKind =>
    classifyFilingRefusal(apiError(over)).kind;

  it('maps every closed server code to its own member', () => {
    expect(kind({ kind: 'validation', code: 'tracker_source_not_failed' })).toBe('not_failed');
    expect(kind({ kind: 'validation', code: 'tracker_source_superseded' })).toBe('superseded');
    expect(kind({ kind: 'validation', code: 'tracker_content_refused' })).toBe('content_refused');
    expect(kind({ kind: 'conflict', code: 'tracker_write_disabled' })).toBe('write_disabled');
    expect(kind({ kind: 'conflict', code: 'tracker_reauth_required' })).toBe('reauth_required');
    expect(kind({ kind: 'conflict', code: 'tracker_target_missing' })).toBe('target_missing');
    expect(kind({ code: 'tracker_provider_unavailable' })).toBe('provider_unavailable');
    expect(kind({ code: 'tracker_preview_changed' })).toBe('preview_changed');
  });

  it('maps status classes to lost, forbidden, unauthorized, not_found, too_large and throttled', () => {
    expect(kind({ kind: 'unauthenticated', status: 401 })).toBe('unauthorized');
    expect(kind({ kind: 'forbidden', status: 403 })).toBe('forbidden');
    expect(kind({ kind: 'csrf_failed', status: 403 })).toBe('forbidden');
    expect(kind({ kind: 'not_found', status: 404 })).toBe('not_found');
    expect(kind({ kind: 'payload_too_large', status: 413 })).toBe('too_large');
    expect(kind({ kind: 'unavailable', status: 503 })).toBe('lost');
    expect(kind({ kind: 'network', status: 0 })).toBe('lost');
    expect(kind({ kind: 'timeout', status: 0 })).toBe('lost');
    expect(kind({ kind: 'unexpected', status: 500 })).toBe('lost');
    expect(
      classifyFilingRefusal(apiError({ kind: 'rate_limited', status: 429, retryAfterSeconds: 30 })),
    ).toEqual({ kind: 'throttled', retryAfterSeconds: 30 });
  });

  it('keeps only the request id for an unknown code and drops data on forbidden/unauthorized', () => {
    expect(
      classifyFilingRefusal(apiError({ kind: 'conflict', code: 'something_new', status: 409 })),
    ).toEqual({ kind: 'other', requestId: 'req-7' });
    expect(dropsFilingData({ kind: 'forbidden' })).toBe(true);
    expect(dropsFilingData({ kind: 'unauthorized' })).toBe(true);
    expect(dropsFilingData({ kind: 'lost' })).toBe(false);
    expect(filingRefusalOf(new Error('bug'))).toBeNull();
  });

  it('keeps only an https URL for the issue link', () => {
    expect(usableIssueUrl('https://acme.atlassian.net/browse/PAY-1')).toBe(
      'https://acme.atlassian.net/browse/PAY-1',
    );
    expect(usableIssueUrl('http://acme.atlassian.net/browse/PAY-1')).toBeNull();
    expect(usableIssueUrl('javascript:alert(1)')).toBeNull();
    expect(usableIssueUrl(null)).toBeNull();
  });
});

describe('TrackerFilingDataService', () => {
  let http: HttpTestingController;
  let service: TrackerFilingDataService;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideApi(baseUrl),
        provideHttpClientTesting(),
        provideZonelessChangeDetection(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    service = TestBed.inject(TrackerFilingDataService);
  });

  afterEach(() => {
    http.verify();
    TestBed.resetTestingModule();
  });

  const body = {
    connectionId: 'c1',
    source: { manual_result_id: 'r1' },
  };

  it('previews with the connection and source and returns the answer', async () => {
    const pending = service.preview('p1', body);
    const request = await takeRequest(http, at(previewUrl));
    expect(request.request.method).toBe('POST');
    expect(JSON.parse(request.request.body as string)).toEqual({
      connection_id: 'c1',
      source: { manual_result_id: 'r1' },
    });
    const answer = {
      provider: 'jira_cloud',
      title: 'T',
      description: '{}',
      evidence_url: 'https://evidgate.test/r',
      content_hash: 'h1',
    };
    request.flush(JSON.stringify(answer), { headers: JSON_HEADERS });
    expect(await pending).toEqual(answer);
  });

  it('creates under the Idempotency-Key with the content hash sent back verbatim', async () => {
    const pending = service.create('p1', body, 'h1', 'key-1');
    const request = await takeRequest(http, at(issuesUrl));
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('Idempotency-Key')).toBe('key-1');
    expect(JSON.parse(request.request.body as string)).toEqual({
      connection_id: 'c1',
      source: { manual_result_id: 'r1' },
      content_hash: 'h1',
    });
    request.flush(
      JSON.stringify({
        id: operationId,
        connection_id: 'c1',
        state: 'reserved',
        refusal_reason: null,
        issue_key: null,
        tracker_item_id: null,
        reserved_at: '2026-12-24T10:00:00Z',
        already_filed: false,
      }),
      { headers: JSON_HEADERS },
    );
    expect((await pending).state).toBe('reserved');
  });

  it('reads one filing and classifies a refusal as TrackerFilingError', async () => {
    const pending = service.read('p1', operationId);
    const request = await takeRequest(http, at(issuesUrl + '/' + operationId));
    expect(request.request.method).toBe('GET');
    request.flush(envelope('tracker_reauth_required'), {
      status: 409,
      statusText: 'Conflict',
      headers: JSON_HEADERS,
    });
    const caught = await pending.catch((cause: unknown) => cause);
    expect(caught).toBeInstanceOf(TrackerFilingError);
    expect((caught as TrackerFilingError).refusal).toEqual({ kind: 'reauth_required' });
  });

  it('finds the issue URL by key and matches the tracker item id, else answers null', async () => {
    const lookup = service.issueUrl('p1', 'PAY-1', 'item-1');
    const request = await takeRequest(http, at(baseUrl + '/projects/p1/tracker-bugs'));
    expect(request.request.urlWithParams).toContain('q=PAY-1');
    request.flush(
      JSON.stringify({
        items: [
          {
            tracker_item_id: 'item-1',
            provider: 'jira_cloud',
            key: 'PAY-1',
            title: null,
            url: 'https://acme.atlassian.net/browse/PAY-1',
            is_open: true,
          },
        ],
        next_cursor: null,
      }),
      { headers: JSON_HEADERS },
    );
    expect(await lookup).toBe('https://acme.atlassian.net/browse/PAY-1');

    const other = service.issueUrl('p1', 'PAY-2', 'item-2');
    const second = await takeRequest(http, at(baseUrl + '/projects/p1/tracker-bugs'));
    second.flush(
      JSON.stringify({
        items: [
          {
            tracker_item_id: 'item-9',
            provider: 'linear',
            key: 'PAY-2',
            title: null,
            url: 'https://linear.app/acme/issue/PAY-2',
            is_open: true,
          },
        ],
        next_cursor: null,
      }),
      { headers: JSON_HEADERS },
    );
    expect(await other).toBeNull();
  });

  it('falls back to null when the issue URL lookup is refused or has no tracker item id', async () => {
    const lookup = service.issueUrl('p1', 'PAY-1', 'item-1');
    const request = await takeRequest(http, at(baseUrl + '/projects/p1/tracker-bugs'));
    request.flush(envelope('forbidden'), {
      status: 403,
      statusText: 'Forbidden',
      headers: JSON_HEADERS,
    });
    expect(await lookup).toBeNull();

    expect(await service.issueUrl('p1', 'PAY-1', null)).toBeNull();
    http.expectNone(at(baseUrl + '/projects/p1/tracker-bugs'));
  });
});
