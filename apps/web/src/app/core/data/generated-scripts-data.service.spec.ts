import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type {
  GeneratedScriptDetailDto,
  GeneratedScriptListResponse,
  ProjectTestabilityDto,
} from '@evidgate/sdk';

import { JSON_HEADERS, takeRequest } from '../../shared/testing/http-data.testing';
import { provideApi } from '../http/api-client';
import { API_BASE_PATH } from '../http/api-origin';
import { ApiRequestError } from '../http/api-error';
import { createIntent } from '../http/intent';
import { GeneratedScriptsDataService } from './generated-scripts-data.service';

const API = `${location.origin}${API_BASE_PATH}`;
const LIST_URL = `${API}/projects/p1/generated-scripts`;
const SCRIPT_URL = `${LIST_URL}/s1`;

const LIST: GeneratedScriptListResponse = {
  items: [],
  next_cursor: null,
};

const DETAIL: GeneratedScriptDetailDto = {
  script_id: 's1',
  manual_case: { id: 'c1', code: 'AUTH-001', version_no: 2 },
  environment_key: 'staging',
  state: 'draft',
  version: 4,
  content_hash: 'sha256:aa',
  lint_state: 'passed',
  revision: { state: 'none' },
  steps: [],
  created_at: '2026-12-01T00:00:00Z',
  stability: { signal: 'no_evidence', runs: [] },
};

const TESTABILITY: ProjectTestabilityDto = {
  score: 80,
  formula_version: 1,
  evidence_counts: {
    bound: 4,
    not_applicable: 1,
    unbound: 1,
    cases: 3,
    cases_without_element_steps: 1,
  },
};

function at(urlPart: string) {
  return (request: { url: string }) =>
    request.url === urlPart || request.url.startsWith(`${urlPart}?`);
}

describe('GeneratedScriptsDataService', () => {
  let http: HttpTestingController;
  let data: GeneratedScriptsDataService;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideApi(API),
        provideHttpClientTesting(),
        provideZonelessChangeDetection(),
        { provide: PlatformLocation, useClass: BrowserPlatformLocation },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    data = TestBed.inject(GeneratedScriptsDataService);
  });

  afterEach(() => {
    http.verify();
    TestBed.resetTestingModule();
  });

  it('sends every list filter and cursor as the documented query', async () => {
    const pending = data.list('p1', {
      state: 'flaky',
      case: '018f0000-0000-7000-8000-00000000c001',
      revision_state: 'approved',
      cursor: 'c2',
      limit: 20,
    });
    const request = await takeRequest(http, at(LIST_URL));
    expect(request.request.method).toBe('GET');
    const url = new URL(request.request.urlWithParams);
    expect(Object.fromEntries(url.searchParams)).toEqual({
      state: 'flaky',
      case: '018f0000-0000-7000-8000-00000000c001',
      revision_state: 'approved',
      cursor: 'c2',
      limit: '20',
    });
    expect(request.request.headers.has('Idempotency-Key')).toBe(false);
    request.flush(JSON.stringify(LIST), { headers: { ...JSON_HEADERS, ETag: '"4"' } });
    await expect(pending).resolves.toEqual(LIST);
  });

  it('reads a script together with the ETag header its next write quotes', async () => {
    const pending = data.read('p1', 's1');
    const request = await takeRequest(http, at(SCRIPT_URL));
    expect(request.request.method).toBe('GET');
    request.flush(JSON.stringify(DETAIL), {
      headers: { ...JSON_HEADERS, ETag: '"4"' },
    });
    await expect(pending).resolves.toEqual({ script: DETAIL, etag: '"4"' });
  });

  it('reads the stored source with its ETag and never sends a mutation header', async () => {
    const pending = data.content('p1', 's1');
    const request = await takeRequest(http, at(`${SCRIPT_URL}/content`));
    expect(request.request.method).toBe('GET');
    expect(request.request.headers.has('Idempotency-Key')).toBe(false);
    const content = { script_id: 's1', content_hash: 'sha256:aa', content: 'print("hi")' };
    request.flush(JSON.stringify(content), {
      headers: { ...JSON_HEADERS, ETag: '"4"' },
    });
    await expect(pending).resolves.toEqual({ content, etag: '"4"' });
  });

  it('reads the project testability', async () => {
    const pending = data.testability('p1');
    const request = await takeRequest(http, at(`${API}/projects/p1/testability`));
    expect(request.request.method).toBe('GET');
    request.flush(JSON.stringify(TESTABILITY), { headers: JSON_HEADERS });
    await expect(pending).resolves.toEqual(TESTABILITY);
  });

  it('approves with the content hash in the body and both headers', async () => {
    const intent = createIntent();
    const pending = data.approve('p1', 's1', 'sha256:aa', '"4"', intent);
    const request = await takeRequest(http, at(`${SCRIPT_URL}/approve`));
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('If-Match')).toBe('"4"');
    expect(request.request.headers.get('Idempotency-Key')).toBe(intent.idempotencyKey);
    expect(JSON.parse(request.request.body as string)).toEqual({ content_hash: 'sha256:aa' });
    const answer = {
      script_id: 's1',
      revision_id: 'r1',
      content_hash: 'sha256:aa',
      lint_state: 'passed',
      approved_by: 'm1',
      approved_at: '2026-12-02T00:00:00Z',
    };
    request.flush(JSON.stringify(answer), { status: 201, statusText: '', headers: JSON_HEADERS });
    await expect(pending).resolves.toEqual(answer);
  });

  it('asks for a stability check with an empty object body and no If-Match', async () => {
    const intent = createIntent();
    const pending = data.checkStability('p1', 's1', intent);
    const request = await takeRequest(http, at(`${SCRIPT_URL}/stability-check`));
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('Idempotency-Key')).toBe(intent.idempotencyKey);
    expect(request.request.headers.has('If-Match')).toBe(false);
    expect(JSON.parse(request.request.body as string)).toEqual({});
    const answer = { state: 'draft', changed: false, signal: 'no_evidence', runs: [] };
    request.flush(JSON.stringify(answer), { headers: JSON_HEADERS });
    await expect(pending).resolves.toEqual(answer);
  });

  it('activates under If-Match with an empty object body', async () => {
    const intent = createIntent();
    const pending = data.activate('p1', 's1', '"4"', intent);
    const request = await takeRequest(http, at(`${SCRIPT_URL}/activate`));
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('If-Match')).toBe('"4"');
    expect(request.request.headers.get('Idempotency-Key')).toBe(intent.idempotencyKey);
    expect(JSON.parse(request.request.body as string)).toEqual({});
    request.flush(JSON.stringify({ state: 'active', changed: true }), { headers: JSON_HEADERS });
    await expect(pending).resolves.toEqual({ state: 'active', changed: true });
  });

  it('retires with only the reason body and the intent key, no If-Match', async () => {
    const intent = createIntent();
    const pending = data.retire('p1', 's1', 'superseded', intent);
    const request = await takeRequest(http, at(`${SCRIPT_URL}/retire`));
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('Idempotency-Key')).toBe(intent.idempotencyKey);
    expect(request.request.headers.has('If-Match')).toBe(false);
    expect(JSON.parse(request.request.body as string)).toEqual({ reason: 'superseded' });
    request.flush(JSON.stringify({ state: 'retired', changed: true }), { headers: JSON_HEADERS });
    await expect(pending).resolves.toEqual({ state: 'retired', changed: true });
  });

  it('maps a refused write to ApiRequestError with the server code', async () => {
    const pending = data.approve('p1', 's1', 'sha256:aa', '"4"', createIntent());
    const request = await takeRequest(http, at(`${SCRIPT_URL}/approve`));
    request.flush(
      JSON.stringify({
        error: {
          code: 'invalid_transition',
          message: 'Refused',
          request_id: 'req-1',
          retryable: false,
          details: [{ reason: 'unbound_steps' }],
        },
      }),
      { status: 409, statusText: 'Conflict', headers: JSON_HEADERS },
    );
    const error = await pending.catch((e: unknown) => e);
    expect(error).toBeInstanceOf(ApiRequestError);
    expect((error as ApiRequestError).error).toMatchObject({
      kind: 'conflict',
      status: 409,
      code: 'invalid_transition',
      details: [{ reason: 'unbound_steps' }],
    });
  });
});
