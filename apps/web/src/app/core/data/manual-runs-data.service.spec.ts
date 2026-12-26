import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import type {
  CompleteResponse,
  DownloadUrlResponse,
  EnvironmentRevisionDto,
  ManualRunCloseDto,
  ManualRunCreatedDto,
  ManualRunDetailDto,
  ManualRunListResponse,
  ManualRunOutcomeSummaryDto,
  ManualRunReleaseDto,
  ManualResultDto,
  UploadUrlResponse,
} from '@evidgate/sdk';

import { provideApi } from '../http/api-client';
import { PRESIGNED_UPLOAD, type PresignedUpload } from '../http/presigned-upload';
import { JSON_HEADERS, takeRequest } from '../../shared/testing/http-data.testing';
import { ManualRunsDataService } from './manual-runs-data.service';

const BASE = `${location.origin}/v1`;
const signal = new AbortController().signal;

const COUNTS = { total: 1, passed: 0, failed: 0, blocked: 0, skipped: 0, not_executed: 1 };

const LIST: ManualRunListResponse = {
  items: [
    {
      run_id: 'r1',
      name: 'Sprint 12',
      build_label: '1.4.0',
      state: 'open',
      environment_revision_id: null,
      release_id: null,
      case_count: 1,
      counts: COUNTS,
      created_at: '2026-12-20T09:00:00Z',
      closed_at: null,
    },
  ],
  next_cursor: 'opaque-cursor',
};

const CREATED: ManualRunCreatedDto = {
  run_id: 'r1',
  state: 'open',
  cases: [
    {
      run_case_id: 'rc1',
      manual_test_case_id: 'mtc1',
      authoring_version_id: 'av1',
      position: 1,
    },
  ],
  excluded: { retired: 0, not_approved: 0 },
};

const DETAIL: ManualRunDetailDto = {
  run_id: 'r1',
  project_id: 'p1',
  name: 'Sprint 12',
  build_label: '1.4.0',
  state: 'open',
  environment_revision_id: null,
  release_id: null,
  case_count: 1,
  counts: COUNTS,
  created_at: '2026-12-20T09:00:00Z',
  closed_at: null,
  manual_evidence_revision_id: null,
  content_hash: null,
  cases: [
    {
      run_case_id: 'rc1',
      manual_test_case_id: 'mtc1',
      authoring_version_id: 'av1',
      version_no: 1,
      position: 1,
      content: { title: 'Case one', steps: { steps: [] } },
      latest_result: null,
    },
  ],
  next_cursor: null,
};

const RESULT: ManualResultDto = {
  result_id: 'res1',
  run_case_id: 'rc1',
  status: 'passed',
  note: 'looks right',
  executed_by: 'user-1',
  executed_at: '2026-12-20T10:00:00Z',
  sequence: 1,
  files: [],
};

const UPLOAD: UploadUrlResponse = {
  artifact_id: 'a1',
  object_key: 'key-1',
  upload_url: 'https://storage.example/put',
  required_headers: { 'x-signature': 'signed' },
  expires_at: '2026-12-20T10:05:00Z',
  sensitivity: 'normal',
};

const COMPLETE: CompleteResponse = {
  artifact_id: 'a1',
  state: 'ready',
  bytes: 3,
  scan_state: 'pending',
  failure_code: null,
};

const SUMMARY: ManualRunOutcomeSummaryDto = {
  manual_run_id: 'r1',
  state: 'open',
  counts: COUNTS,
  features: [],
  requirements: [],
};

const CLOSE: ManualRunCloseDto = {
  run_id: 'r1',
  manual_evidence_revision_id: 'ev1',
  release_id: null,
  content_hash: 'sha256:' + 'a'.repeat(64),
  case_count: 1,
  without_result_count: 1,
};

const RELEASE: ManualRunReleaseDto = { run_id: 'r1', release_id: 'rel1' };

const REVISION: EnvironmentRevisionDto = {
  revision_id: 'env1',
  environment_id: 'e1',
  environment_key: 'staging',
  project_id: 'p1',
  revision_no: 2,
  revision_hash: 'sha256:' + 'b'.repeat(64),
  base_urls: {},
  dependency_versions: {},
  secret_refs: [],
  created_at: '2026-12-01T09:00:00Z',
};

const DOWNLOAD: DownloadUrlResponse = {
  artifact_id: 'a1',
  download_url: 'https://storage.example/get',
  expires_at: '2026-12-20T10:05:00Z',
};

describe('ManualRunsDataService', () => {
  let service: ManualRunsDataService;
  let http: HttpTestingController;
  let presigned: ReturnType<typeof vi.fn<PresignedUpload>>;

  beforeEach(() => {
    presigned = vi.fn<PresignedUpload>().mockResolvedValue({ kind: 'sent' });
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        provideApi(`${location.origin}/v1`),
        provideHttpClientTesting(),
        { provide: PlatformLocation, useClass: BrowserPlatformLocation },
        { provide: PRESIGNED_UPLOAD, useValue: presigned },
      ],
    });
    service = TestBed.inject(ManualRunsDataService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('lists a project runs with the opaque cursor and page limit', async () => {
    const pending = service.list('p1', { cursor: 'opaque+/=', limit: 50 }, signal);
    const request = await takeRequest(http, `${BASE}/projects/p1/manual-runs`);
    expect(request.request.method).toBe('GET');
    expect(Object.fromEntries(new URL(request.request.urlWithParams).searchParams)).toEqual({
      cursor: 'opaque+/=',
      limit: '50',
    });
    request.flush(JSON.stringify(LIST), { headers: JSON_HEADERS });
    await expect(pending).resolves.toEqual(LIST);
  });

  it('creates a run with the caller key and body', async () => {
    const body = {
      name: 'Sprint 12',
      build_label: '1.4.0',
      selection: { case_ids: ['c1'] },
    };
    const pending = service.create('p1', body, 'key-create', signal);
    const request = await takeRequest(http, `${BASE}/projects/p1/manual-runs`);
    expect(request.request.method).toBe('POST');
    expect(JSON.parse(String(request.request.body))).toEqual(body);
    expect(request.request.headers.get('Idempotency-Key')).toBe('key-create');
    request.flush(JSON.stringify(CREATED), {
      status: 201,
      statusText: 'Created',
      headers: JSON_HEADERS,
    });
    await expect(pending).resolves.toEqual(CREATED);
  });

  it('reads one page of a run cases with cursor and limit', async () => {
    const pending = service.get('r1', { cursor: 'c2', limit: 200 }, signal);
    const request = await takeRequest(http, `${BASE}/manual-runs/r1`);
    expect(request.request.method).toBe('GET');
    expect(Object.fromEntries(new URL(request.request.urlWithParams).searchParams)).toEqual({
      cursor: 'c2',
      limit: '200',
    });
    request.flush(JSON.stringify(DETAIL), { headers: JSON_HEADERS });
    await expect(pending).resolves.toEqual(DETAIL);
  });

  it('records a result with the caller key and body', async () => {
    const body = { run_case_id: 'rc1', status: 'passed' as const, note: 'looks right' };
    const pending = service.record('r1', body, 'key-record', signal);
    const request = await takeRequest(http, `${BASE}/manual-runs/r1/results`);
    expect(request.request.method).toBe('POST');
    expect(JSON.parse(String(request.request.body))).toEqual(body);
    expect(request.request.headers.get('Idempotency-Key')).toBe('key-record');
    request.flush(JSON.stringify(RESULT), { headers: JSON_HEADERS });
    await expect(pending).resolves.toEqual(RESULT);
  });

  it('requests an evidence upload URL and completes it with their own keys', async () => {
    const body = {
      kind: 'screenshot' as const,
      media_type: 'image/png',
      bytes: 3,
      sha256: 'sha256:' + 'c'.repeat(64),
      file_name: 'shot.png',
    };
    const urlPending = service.requestUpload('r1', 'rc1', body, 'key-url', signal);
    const urlRequest = await takeRequest(http, `${BASE}/manual-runs/r1/cases/rc1/files/upload-url`);
    expect(urlRequest.request.method).toBe('POST');
    expect(JSON.parse(String(urlRequest.request.body))).toEqual(body);
    expect(urlRequest.request.headers.get('Idempotency-Key')).toBe('key-url');
    urlRequest.flush(JSON.stringify(UPLOAD), { headers: JSON_HEADERS });
    await expect(urlPending).resolves.toEqual(UPLOAD);

    const pending = service.complete('r1', 'rc1', 'a1', 'key-complete', signal);
    const request = await takeRequest(http, `${BASE}/manual-runs/r1/cases/rc1/files/a1/complete`);
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('Idempotency-Key')).toBe('key-complete');
    request.flush(JSON.stringify(COMPLETE), { headers: JSON_HEADERS });
    await expect(pending).resolves.toEqual(COMPLETE);
  });

  it('hands bytes to the presigned transport outside HttpClient and returns its outcome', async () => {
    const transfer = {
      url: UPLOAD.upload_url,
      headers: UPLOAD.required_headers,
      body: new Blob(['abc']),
      signal,
      onProgress: vi.fn(),
    };
    await expect(service.send(transfer)).resolves.toEqual({ kind: 'sent' });
    expect(presigned).toHaveBeenCalledTimes(1);
    expect(presigned).toHaveBeenCalledWith(transfer);
    http.expectNone(() => true);
  });

  it('reads the summary and the environment revision by id', async () => {
    const summaryPending = service.summary('r1', signal);
    const summaryRequest = await takeRequest(http, `${BASE}/manual-runs/r1/summary`);
    expect(summaryRequest.request.method).toBe('GET');
    summaryRequest.flush(JSON.stringify(SUMMARY), { headers: JSON_HEADERS });
    await expect(summaryPending).resolves.toEqual(SUMMARY);

    const revisionPending = service.getEnvironmentRevision('env1', signal);
    const revisionRequest = await takeRequest(http, `${BASE}/environment-revisions/env1`);
    expect(revisionRequest.request.method).toBe('GET');
    revisionRequest.flush(JSON.stringify(REVISION), { headers: JSON_HEADERS });
    await expect(revisionPending).resolves.toEqual(REVISION);
  });

  it('closes and binds a run with each key and the release body', async () => {
    const closePending = service.close('r1', 'key-close', signal);
    const closeRequest = await takeRequest(http, `${BASE}/manual-runs/r1/close`);
    expect(closeRequest.request.method).toBe('POST');
    expect(closeRequest.request.headers.get('Idempotency-Key')).toBe('key-close');
    closeRequest.flush(JSON.stringify(CLOSE), { headers: JSON_HEADERS });
    await expect(closePending).resolves.toEqual(CLOSE);

    const bindPending = service.bind('r1', 'rel1', 'key-bind', signal);
    const bindRequest = await takeRequest(http, `${BASE}/manual-runs/r1/release`);
    expect(bindRequest.request.method).toBe('POST');
    expect(JSON.parse(String(bindRequest.request.body))).toEqual({ release_id: 'rel1' });
    expect(bindRequest.request.headers.get('Idempotency-Key')).toBe('key-bind');
    bindRequest.flush(JSON.stringify(RELEASE), { headers: JSON_HEADERS });
    await expect(bindPending).resolves.toEqual(RELEASE);
  });

  it('asks for a download URL on demand', async () => {
    const pending = service.getArtifactDownloadUrl('a1', signal);
    const request = await takeRequest(http, `${BASE}/artifacts/a1/download-url`);
    expect(request.request.method).toBe('GET');
    request.flush(JSON.stringify(DOWNLOAD), { headers: JSON_HEADERS });
    await expect(pending).resolves.toEqual(DOWNLOAD);
  });

  it('returns a typed refusal instead of manufacturing a result', async () => {
    const pending = service.record('r1', { run_case_id: 'rc1', status: 'passed' }, 'k', signal);
    const rejected = expect(pending).rejects.toMatchObject({
      error: { status: 409, code: 'manual_run_closed' },
    });
    const request = await takeRequest(http, `${BASE}/manual-runs/r1/results`);
    request.flush(
      JSON.stringify({
        error: {
          code: 'manual_run_closed',
          message: 'Run closed',
          request_id: 'request-1',
          retryable: false,
        },
      }),
      { status: 409, statusText: 'Conflict', headers: JSON_HEADERS },
    );
    await rejected;
  });
});
