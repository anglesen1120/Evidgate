import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { takeRequest, JSON_HEADERS } from '../../shared/testing/http-data.testing';
import { provideApi } from '../http/api-client';
import { API_BASE_PATH } from '../http/api-origin';
import type { ApiError } from '../http/api-error';
import {
  classifyBugLinkRefusal,
  linkRequest,
  TrackerBugsDataService,
  type BugLinkRefusal,
} from './tracker-bugs-data.service';

const baseUrl = location.origin + API_BASE_PATH;
const links = `${baseUrl}/projects/p1/tracker-item-links`;

function failure(kind: ApiError['kind'], reason?: string): ApiError {
  return {
    kind,
    status: 0,
    code: 'x',
    message: 'm',
    requestId: null,
    retryable: false,
    details: reason ? [{ reason }] : [],
    retryAfterSeconds: null,
  };
}

describe('TrackerBugsDataService', () => {
  function setup() {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideApi(baseUrl),
        provideHttpClientTesting(),
      ],
    });
    return {
      service: TestBed.inject(TrackerBugsDataService),
      http: TestBed.inject(HttpTestingController),
    };
  }

  it('names exactly one target when listing a case links', async () => {
    const { service, http } = setup();
    const target = { projectId: 'p1', caseId: 'c1' };
    for (const [kind, parameter] of [
      ['manual', 'manual_test_case_id'],
      ['automated', 'test_case_id'],
    ] as const) {
      const pending = service.listLinks({ ...target, kind });
      const request = await takeRequest(http, links);
      expect(new URL(request.request.urlWithParams).search).toBe(`?${parameter}=c1`);
      request.flush(JSON.stringify({ items: [], has_more: false }), { headers: JSON_HEADERS });
      await pending;
    }
    http.verify();
  });

  it('sends the intent key with a create and a delete', async () => {
    const { service, http } = setup();
    const body = linkRequest({ projectId: 'p1', kind: 'automated', caseId: 'c1' }, 'item-1');
    const created = service.createLink('p1', body, 'key-1');
    const post = await takeRequest(http, (sent) => sent.method === 'POST');
    expect(post.request.headers.get('Idempotency-Key')).toBe('key-1');
    expect(post.request.url).toBe(links);
    post.flush(JSON.stringify({ link_id: 'l1' }), {
      status: 201,
      statusText: 'Created',
      headers: JSON_HEADERS,
    });
    await expect(created).resolves.toEqual({ link_id: 'l1' });

    const removed = service.deleteLink('p1', 'l1', 'key-2');
    const del = await takeRequest(http, (sent) => sent.method === 'DELETE');
    expect(del.request.url).toBe(`${links}/l1`);
    expect(del.request.headers.get('Idempotency-Key')).toBe('key-2');
    del.flush(null, { status: 204, statusText: 'No Content' });
    await removed;
    http.verify();
  });

  it('puts exactly one case id in the link body', () => {
    const base = { projectId: 'p1', caseId: 'c1' };
    expect(linkRequest({ ...base, kind: 'manual' }, 'i')).toEqual({
      tracker_item_id: 'i',
      manual_test_case_id: 'c1',
    });
    expect(linkRequest({ ...base, kind: 'automated' }, 'i')).toEqual({
      tracker_item_id: 'i',
      test_case_id: 'c1',
    });
  });

  const refusals: readonly [ApiError['kind'], string | undefined, BugLinkRefusal][] = [
    ['conflict', 'already_linked', 'already_linked'],
    ['conflict', 'something_else', 'other'],
    ['validation', 'not_a_bug', 'not_a_bug'],
    ['validation', 'bug_not_found', 'bug_not_found'],
    ['validation', 'case_not_found', 'case_not_found'],
    ['validation', 'one_target_required', 'other'],
    ['not_found', undefined, 'link_not_found'],
    ['forbidden', undefined, 'forbidden'],
    ['rate_limited', undefined, 'busy'],
    ['timeout', undefined, 'network'],
    ['unexpected', undefined, 'other'],
  ];

  it.each(refusals)('classifies %s / %s as %s', (kind, reason, expected) => {
    expect(classifyBugLinkRefusal(failure(kind, reason))).toBe(expected);
  });
});
