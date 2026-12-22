import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { HttpHeaders } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { CreateTestReportRequest } from '@evidgate/sdk';
import { provideApi } from '../http/api-client';
import { isApiRequestError } from '../http/api-error';
import { ApiGateway } from '../http/api-gateway';
import { API_BASE_PATH } from '../http/api-origin';
import { BINARY_BODY_LIMIT_BYTES, BINARY_TRANSPORT_HEADER } from '../http/binary-transport';
import { JSON_HEADERS, takeRequest } from '../../shared/testing/http-data.testing';
import {
  REPORT_FILE_TOO_LARGE_FOR_BROWSER,
  REPORT_MEDIA_TYPES,
  ReportsDataService,
  type ReportFormat,
} from './reports-data.service';

const baseUrl = location.origin + API_BASE_PATH;
const listUrl = baseUrl + '/projects/p1/authoring/reports';
const reportId = '018f0000-0000-7000-8000-000000000101';
const jobId = '018f0000-0000-7000-8000-000000000202';
const oneUrl = listUrl + '/' + reportId;
const jobUrl = listUrl + '/jobs/' + jobId;
const downloadUrl = oneUrl + '/download';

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

function mediaTypeFor(format: ReportFormat): string {
  const media = REPORT_MEDIA_TYPES[format];
  if (!media) throw new Error('missing report media type');
  return media;
}

describe('ReportsDataService', () => {
  let http: HttpTestingController;
  let service: ReportsDataService;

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
    service = TestBed.inject(ReportsDataService);
  });

  afterEach(() => {
    http.verify();
    TestBed.resetTestingModule();
  });

  it('lists with the cursor and limit as query parameters', async () => {
    const read = service.listReports('p1', { cursor: 'after:r0', limit: 20 });
    const request = await takeRequest(http, at(listUrl));
    expect(request.request.method).toBe('GET');
    const query = new URL(request.request.urlWithParams).searchParams;
    expect([...query]).toEqual([
      ['cursor', 'after:r0'],
      ['limit', '20'],
    ]);
    const page = { items: [], next_cursor: null };
    request.flush(JSON.stringify(page), { headers: JSON_HEADERS });
    expect(await read).toEqual(page);
  });

  it('creates under the Idempotency-Key sent with the body', async () => {
    const body: CreateTestReportRequest = {
      scope_kind: 'feature_nodes',
      selected_ids: ['018f0000-0000-7000-8000-000000000001'],
      language: 'vi',
      sections: ['execution', 'test_cases'],
    };
    const created = service.createReport('p1', body, 'intent-report');
    const request = await takeRequest(http, at(listUrl));
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('Idempotency-Key')).toBe('intent-report');
    expect(JSON.parse(request.request.body as string)).toEqual(body);
    request.flush(JSON.stringify({ job_id: jobId }), {
      status: 202,
      statusText: 'Accepted',
      headers: JSON_HEADERS,
    });
    expect(await created).toEqual({ job_id: jobId });
  });

  it('polls a job by its id', async () => {
    const polled = service.getJob('p1', jobId);
    const request = await takeRequest(http, at(jobUrl));
    expect(request.request.method).toBe('GET');
    const job = {
      job_id: jobId,
      state: 'pending',
      report_id: null,
      failure_reason: null,
    };
    request.flush(JSON.stringify(job), { headers: JSON_HEADERS });
    expect(await polled).toEqual(job);
  });

  it('reads a report detail by its id', async () => {
    const read = service.getReport('p1', reportId);
    const request = await takeRequest(http, at(oneUrl));
    expect(request.request.method).toBe('GET');
    const detail = {
      report_id: reportId,
      job_id: jobId,
      scope_kind: 'requirements',
      language: 'en',
      content_hash: 'sha256:' + '1'.repeat(64),
      created_at: '2026-11-20T09:40:00Z',
      schema_version: 1,
      selected_ids: ['018f0000-0000-7000-8000-000000000001'],
      sections: ['execution'],
      payload: {},
    };
    request.flush(JSON.stringify(detail), { headers: JSON_HEADERS });
    expect(await read).toEqual(detail);
  });

  it.each(['xlsx', 'docx', 'pdf'] as const)(
    'downloads %s bytes with the fixed filename and media type',
    async (format) => {
      const call = service.downloadReport('p1', reportId, format);
      const request = await takeRequest(http, at(oneUrl + '/download'));
      expect(request.request.method).toBe('GET');
      expect(request.request.responseType).toBe('arraybuffer');
      expect(request.request.headers.has(BINARY_TRANSPORT_HEADER)).toBe(false);
      expect([...new URL(request.request.urlWithParams).searchParams]).toEqual([
        ['format', format],
      ]);
      const bytes = new Uint8Array([0x50, 0x4b, 3, 4, 0xff]);
      request.flush(bytes.buffer, {
        headers: new HttpHeaders({
          'Content-Type': mediaTypeFor(format),
          'Content-Disposition': `attachment; filename="test-report-${reportId}.${format}"`,
        }),
      });
      const result = await call;
      expect(result.filename).toBe(`test-report-${reportId}.${format}`);
      expect(result.blob.type).toBe(mediaTypeFor(format));
      expect(new Uint8Array(await result.blob.arrayBuffer())).toEqual(bytes);
      expect(request.request.url.startsWith(downloadUrl)).toBe(true);
    },
  );

  it.each([
    ['the report id as requested', reportId],
    ['an upper-case report id in the URL', reportId.toUpperCase()],
  ])(
    'accepts the header ASP.NET SetHttpFileName emits for %s and keeps the server name',
    async (_case, requested) => {
      const name = `test-report-${reportId}.xlsx`;
      const call = service.downloadReport('p1', requested, 'xlsx');
      const request = await takeRequest(http, at(`${listUrl}/${requested}/download`));
      request.flush(new Uint8Array([1]).buffer, {
        headers: new HttpHeaders({
          'Content-Type': mediaTypeFor('xlsx'),
          'Content-Disposition': `attachment; filename=${name}; filename*=UTF-8''${name}`,
        }),
      });
      expect((await call).filename).toBe(name);
    },
  );

  it('refuses a download disposition with a second filename parameter', async () => {
    const call = service.downloadReport('p1', reportId, 'xlsx');
    const request = await takeRequest(http, at(downloadUrl));
    request.flush(new Uint8Array([1]).buffer, {
      headers: new HttpHeaders({
        'Content-Type': mediaTypeFor('xlsx'),
        'Content-Disposition': `attachment; filename="a.xlsx"; filename="test-report-${reportId}.xlsx"`,
      }),
    });
    await expect(call).rejects.toThrow('fixed server filename');
  });

  it('refuses a download with a server-chosen filename', async () => {
    const call = service.downloadReport('p1', reportId, 'xlsx');
    const request = await takeRequest(http, at(downloadUrl));
    request.flush(new Uint8Array([1]).buffer, {
      headers: new HttpHeaders({
        'Content-Type': mediaTypeFor('xlsx'),
        'Content-Disposition': 'attachment; filename="other-report.xlsx"',
      }),
    });
    await expect(call).rejects.toThrow('fixed server filename');
  });

  it('refuses a download with a mismatched media type', async () => {
    const call = service.downloadReport('p1', reportId, 'xlsx');
    const request = await takeRequest(http, at(downloadUrl));
    request.flush(new Uint8Array([1]).buffer, {
      headers: new HttpHeaders({
        'Content-Type': 'application/pdf',
        'Content-Disposition': `attachment; filename="test-report-${reportId}.xlsx"`,
      }),
    });
    await expect(call).rejects.toThrow('unexpected media type');
  });

  it('maps a 422 download refusal with its details', async () => {
    const call = service.downloadReport('p1', reportId, 'pdf');
    const request = await takeRequest(http, at(downloadUrl));
    const text = envelope('report_pdf_limit_exceeded', [{ reason: 'pdf_rows' }]);
    const bytes = new Uint8Array(text.length);
    for (let index = 0; index < text.length; index += 1) bytes[index] = text.charCodeAt(index);
    request.flush(bytes.buffer, {
      status: 422,
      statusText: 'Unprocessable Entity',
      headers: new HttpHeaders({ 'Content-Type': 'application/json' }),
    });
    const failure = await call.catch((error: unknown) => error);
    expect(isApiRequestError(failure)).toBe(true);
    expect(isApiRequestError(failure) && failure.error).toMatchObject({
      kind: 'validation',
      status: 422,
      code: 'report_pdf_limit_exceeded',
      details: [{ reason: 'pdf_rows' }],
    });
  });

  it('maps a 429 list refusal with Retry-After', async () => {
    const call = service.listReports('p1').catch((error: unknown) => error);
    const request = await takeRequest(http, at(listUrl));
    request.flush(envelope('rate_limited'), {
      status: 429,
      statusText: 'Too Many Requests',
      headers: { ...JSON_HEADERS, 'Retry-After': '7' },
    });
    const failure = await call;
    expect(isApiRequestError(failure) && failure.error).toMatchObject({
      kind: 'rate_limited',
      status: 429,
      retryAfterSeconds: 7,
    });
  });

  it('reports a download larger than the browser transport cap as a browser limit error', async () => {
    const call = service.downloadReport('p1', reportId, 'pdf').catch((error: unknown) => error);
    const request = await takeRequest(http, at(downloadUrl));
    request.flush(new ArrayBuffer(BINARY_BODY_LIMIT_BYTES + 1), {
      headers: new HttpHeaders({
        'Content-Type': mediaTypeFor('pdf'),
        'Content-Disposition': `attachment; filename="test-report-${reportId}.pdf"`,
      }),
    });
    const failure = await call;
    expect(isApiRequestError(failure) && failure.error).toMatchObject({
      code: REPORT_FILE_TOO_LARGE_FOR_BROWSER,
      status: 0,
      retryable: false,
    });
  });
});

// The browser transport never delivers a header holding a line break, so the gateway is stubbed.
describe('ReportsDataService with a raw disposition header', () => {
  afterEach(() => TestBed.resetTestingModule());

  it('refuses a disposition with a line break', async () => {
    const disposition = `attachment; filename="test-report-${reportId}.xlsx"\r\nX-Injected: 1`;
    const data = new Blob(['xlsx'], { type: REPORT_MEDIA_TYPES.xlsx });
    const callWithResponse = vi
      .fn()
      .mockResolvedValue({ data, status: 200, headers: { get: () => disposition } });
    TestBed.configureTestingModule({
      providers: [{ provide: ApiGateway, useValue: { callWithResponse } }],
    });
    await expect(
      TestBed.inject(ReportsDataService).downloadReport('p1', reportId, 'xlsx'),
    ).rejects.toThrow('fixed server filename');
  });
});
