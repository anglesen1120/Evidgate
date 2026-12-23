import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';

import { API_CLIENT, provideApi } from '../http/api-client';
import { ApiRequestError } from '../http/api-error';
import { JSON_HEADERS, takeRequest } from '../../shared/testing/http-data.testing';
import {
  AuthoringGenerationDataService,
  CHECKLIST_MAX_PAGES,
  CHECKLIST_PAGE_LIMIT,
} from './authoring-generation-data.service';

const BASE = `${location.origin}/v1/projects/project-1`;
const SIGNAL = new AbortController().signal;
const ITEM = {
  item_id: 'item-1',
  node_id: 'node-1',
  title: 'Synthetic title',
  description: null,
  priority: 'high' as const,
  state: 'draft' as const,
  source: 'ai' as const,
  position: 1,
  version: 1,
};
const TEMPLATE = {
  id: 'tpl-1',
  seed_code: 'qa',
  seed_version: 3,
  output_kind: 'checklist' as const,
  locale: 'en' as const,
  profile_defaults: { name: 'QA profile' },
  content_hash: 'hash',
  provenance: 'seed',
};

describe('AuthoringGenerationDataService', () => {
  let service: AuthoringGenerationDataService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideApi(`${location.origin}/v1`),
        provideHttpClientTesting(),
        { provide: PlatformLocation, useClass: BrowserPlatformLocation },
      ],
    });
    service = TestBed.inject(AuthoringGenerationDataService);
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  it('creates a text intake with the Idempotency-Key and the exact signal', async () => {
    const post = vi.spyOn(TestBed.inject(API_CLIENT), 'post');
    const body = { kind: 'text' as const, feature_node_id: 'node-1', text: 'Requirement' };
    const pending = service.createIntake('project-1', body, 'key-1', SIGNAL);
    const request = await takeRequest(http, `${BASE}/authoring/intakes`);
    expect(post).toHaveBeenCalledWith(expect.objectContaining({ signal: SIGNAL }));
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('Idempotency-Key')).toBe('key-1');
    expect(JSON.parse(String(request.request.body))).toEqual(body);
    request.flush(JSON.stringify({ intake_id: 'i1', state: 'ready', caps: {}, version: 1 }), {
      headers: JSON_HEADERS,
    });
    await expect(pending).resolves.toMatchObject({ intake_id: 'i1' });
  });

  it('estimates without writing and sends the Idempotency-Key only on create', async () => {
    const estimate = service.estimate(
      'project-1',
      {
        action: 'checklist',
        intake_id: 'i1',
        role_profile_ref: { profile_id: 'tpl-1', version_no: 3, source: 'seed' },
      },
      SIGNAL,
    );
    const request = await takeRequest(http, `${BASE}/authoring/generations/estimate`);
    expect(request.request.method).toBe('POST');
    expect(JSON.parse(String(request.request.body))).toMatchObject({
      action: 'checklist',
      intake_id: 'i1',
    });
    request.flush(
      JSON.stringify({
        model_tier: 'small',
        cache_hit: false,
        credit_cost_micro: 10,
        credits_available_micro: null,
        cap_blocked: false,
        opt_in: 'on',
        output_kind: 'checklist',
        output_schema_version: '1',
      }),
      { headers: JSON_HEADERS },
    );
    await expect(estimate).resolves.toMatchObject({ credits_available_micro: null });

    const created = service.create(
      'project-1',
      {
        action: 'test_case',
        checklist_item_ids: ['item-1'],
        role_profile_ref: { profile_id: 'tpl-1', version_no: 3, source: 'seed' },
      },
      'key-2',
      SIGNAL,
    );
    const post = await takeRequest(http, `${BASE}/authoring/generations`);
    expect(post.request.headers.get('Idempotency-Key')).toBe('key-2');
    post.flush(
      JSON.stringify({
        generation_id: 'g1',
        state: 'queued',
        model_tier: 'small',
        cache_hit: false,
        credit_cost_micro: 10,
      }),
      { headers: JSON_HEADERS },
    );
    await created;
  });

  it('returns the ETag, Retry-After and a missing-ETag null from the detail read', async () => {
    const withHeaders = service.read('project-1', 'g1', SIGNAL);
    const first = await takeRequest(http, `${BASE}/authoring/generations/g1`);
    first.flush(JSON.stringify({ generation_id: 'g1' }), {
      headers: { ...JSON_HEADERS, ETag: '"7"', 'Retry-After': '12' },
    });
    await expect(withHeaders).resolves.toEqual({
      detail: { generation_id: 'g1' },
      etag: '"7"',
      retryAfterSeconds: 12,
    });

    const bare = service.read('project-1', 'g1', SIGNAL);
    const second = await takeRequest(http, `${BASE}/authoring/generations/g1`);
    second.flush(JSON.stringify({ generation_id: 'g1' }), {
      headers: { ...JSON_HEADERS, 'Retry-After': 'soon' },
    });
    await expect(bare).resolves.toEqual({
      detail: { generation_id: 'g1' },
      etag: null,
      retryAfterSeconds: null,
    });
  });

  it('maps a 412 accept to the typed precondition_failed and sends If-Match', async () => {
    const pending = service.accept(
      'project-1',
      'g1',
      { refs: [{ entity_kind: 'checklist_item', entity_id: 'item-1', version_no: 2 }] },
      '"7"',
      'key-3',
      SIGNAL,
    );
    const request = await takeRequest(http, `${BASE}/authoring/generations/g1/accept`);
    expect(request.request.headers.get('If-Match')).toBe('"7"');
    expect(request.request.headers.get('Idempotency-Key')).toBe('key-3');
    request.flush(
      JSON.stringify({
        error: {
          code: 'precondition_failed',
          message: 'stale',
          request_id: 'r1',
          retryable: false,
          details: [{ path: '/version', reason: 'stale' }],
        },
      }),
      { status: 412, statusText: 'Precondition Failed', headers: JSON_HEADERS },
    );
    const error = await pending.then(
      () => null,
      (caught: unknown) => caught,
    );
    expect(error).toBeInstanceOf(ApiRequestError);
    expect((error as ApiRequestError).error.kind).toBe('precondition_failed');
  });

  it('sends cancel with its own Idempotency-Key and answers the new state', async () => {
    const pending = service.cancel('project-1', 'g1', 'key-4', SIGNAL);
    const request = await takeRequest(http, `${BASE}/authoring/generations/g1/cancel`);
    expect(request.request.headers.get('Idempotency-Key')).toBe('key-4');
    request.flush(JSON.stringify({ state: 'canceled', changed: true }), { headers: JSON_HEADERS });
    await expect(pending).resolves.toEqual({ state: 'canceled', changed: true });
  });

  it('walks a bounded checklist list until a wanted id is seen, then stops early', async () => {
    const pending = service.listChecklistItems(
      'project-1',
      { state: 'active', nodeId: 'node-1', wanted: new Set(['item-2']) },
      SIGNAL,
    );
    const first = await takeRequest(http, `${BASE}/authoring/checklist-items`);
    expect(first.request.urlWithParams).toContain('state=active');
    expect(first.request.urlWithParams).toContain('node_id=node-1');
    expect(first.request.urlWithParams).toContain(`limit=${CHECKLIST_PAGE_LIMIT}`);
    first.flush(JSON.stringify({ items: [ITEM], next_cursor: 'c2' }), { headers: JSON_HEADERS });
    const second = await takeRequest(http, `${BASE}/authoring/checklist-items`);
    expect(second.request.urlWithParams).toContain('cursor=c2');
    second.flush(
      JSON.stringify({
        items: [{ ...ITEM, item_id: 'item-2', state: 'active' }],
        next_cursor: 'c3',
      }),
      { headers: JSON_HEADERS },
    );
    await expect(pending).resolves.toEqual({
      items: [ITEM, { ...ITEM, item_id: 'item-2', state: 'active' }],
      complete: true,
    });
  });

  it('marks an unbounded walk incomplete at the page bound and on a repeated cursor', async () => {
    const bounded = service.listChecklistItems('project-1', { state: 'draft' }, SIGNAL);
    for (let page = 1; page <= CHECKLIST_MAX_PAGES; page += 1) {
      const request = await takeRequest(http, `${BASE}/authoring/checklist-items`);
      request.flush(JSON.stringify({ items: [ITEM], next_cursor: `c${page + 1}` }), {
        headers: JSON_HEADERS,
      });
    }
    await expect(bounded).resolves.toEqual({
      items: Array.from({ length: CHECKLIST_MAX_PAGES }, () => ITEM),
      complete: false,
    });

    const repeated = service.listChecklistItems('project-1', { state: 'draft' }, SIGNAL);
    const first = await takeRequest(http, `${BASE}/authoring/checklist-items`);
    first.flush(JSON.stringify({ items: [ITEM], next_cursor: 'c2' }), { headers: JSON_HEADERS });
    const second = await takeRequest(http, `${BASE}/authoring/checklist-items`);
    second.flush(JSON.stringify({ items: [ITEM], next_cursor: 'c2' }), { headers: JSON_HEADERS });
    await expect(repeated).resolves.toEqual({ items: [ITEM, ITEM], complete: false });
  });

  it('reads one manual case by id', async () => {
    const pending = service.readManualCase('project-1', 'case-1', SIGNAL);
    const request = await takeRequest(http, `${BASE}/authoring/manual-cases/case-1`);
    expect(request.request.method).toBe('GET');
    request.flush(JSON.stringify({ case_id: 'case-1', state: 'draft', version: 2 }), {
      headers: JSON_HEADERS,
    });
    await expect(pending).resolves.toMatchObject({ case_id: 'case-1', version: 2 });
  });

  it('picks the highest qa seed template for the kind and locale, or null without one', async () => {
    const found = service.seedRoleProfile('checklist', 'vi', SIGNAL);
    const first = await takeRequest(http, `${location.origin}/v1/role-prompt-templates`);
    expect(first.request.urlWithParams).toContain('locale=vi');
    expect(first.request.urlWithParams).toContain('output_kind=checklist');
    first.flush(
      JSON.stringify({
        items: [
          TEMPLATE,
          { ...TEMPLATE, id: 'tpl-2', seed_version: 5 },
          { ...TEMPLATE, id: 'tpl-3', seed_code: 'dev' },
        ],
        next_cursor: null,
      }),
      { headers: JSON_HEADERS },
    );
    await expect(found).resolves.toEqual({
      ref: { profile_id: 'tpl-2', version_no: 5, source: 'seed' },
      name: 'QA profile',
      code: 'qa',
      version: 5,
    });

    const none = service.seedRoleProfile('test_case', 'en', SIGNAL);
    const other = await takeRequest(http, `${location.origin}/v1/role-prompt-templates`);
    other.flush(JSON.stringify({ items: [{ ...TEMPLATE, seed_code: 'dev' }], next_cursor: null }), {
      headers: JSON_HEADERS,
    });
    await expect(none).resolves.toBeNull();
  });
});
