// The test-report routes, the share links of a report and the anonymous read of a shared one. A
// download needs the response headers as well as the bytes, so the fixed-filename check lives here
// and the presentation layer never sees a server-chosen name.
import { inject, Injectable } from '@angular/core';
import {
  createTestReport,
  createTestReportShare,
  downloadTestReport,
  getSharedTestReport,
  getTestReport,
  getTestReportJob,
  listTestReports,
  listTestReportShares,
  revokeTestReportShare,
  type CreateTestReportRequest,
  type CreateTestReportShareRequest,
  type ListTestReportsData,
  type ListTestReportSharesData,
  type ReportFormat,
  type SharedTestReportDto,
  type TestReportDetailDto,
  type TestReportJobAcceptedDto,
  type TestReportJobDto,
  type TestReportListResponse,
  type TestReportShareCreatedDto,
  type TestReportShareListResponse,
} from '@evidgate/sdk';
import { ApiGateway } from '../http/api-gateway';
import { ApiRequestError, type ApiError } from '../http/api-error';
import {
  BINARY_RESPONSE,
  BINARY_TRANSPORT_HEADER,
  binaryTransport,
} from '../http/binary-transport';

export type { ReportFormat };

export type ReportsQuery = NonNullable<ListTestReportsData['query']>;
export type ReportSharesQuery = NonNullable<ListTestReportSharesData['query']>;

/** One downloaded report file: the bytes the server sent and the fixed name it chose for them. */
export interface ReportFile {
  readonly blob: Blob;
  readonly filename: string;
}

export const REPORT_MEDIA_TYPES: Readonly<Record<ReportFormat, string>> = {
  xlsx: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
  docx: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
  pdf: 'application/pdf',
};

const FILENAME_PARAMETER = /^\s*filename\s*=\s*(?:"([^"]*)"|([^";\s]+))\s*$/;

/**
 * Read the one `filename` parameter of an `attachment` disposition. A header without it, with a
 * second one, or with a line break is refused, so a hostile value never becomes a download name.
 */
function dispositionFilename(disposition: string | null): string | null {
  if (!disposition || /[\r\n]/.test(disposition)) return null;
  const [type, ...parameters] = disposition.split(';');
  if (type?.trim().toLowerCase() !== 'attachment') return null;
  let found: string | null = null;
  for (const parameter of parameters) {
    const match = FILENAME_PARAMETER.exec(parameter);
    if (!match) continue;
    if (found !== null) return null;
    found = match[1] ?? match[2] ?? '';
  }
  return found;
}

/** The browser refused to hold the file because it passed the binary transport cap. */
export const REPORT_FILE_TOO_LARGE_FOR_BROWSER = 'report_file_too_large_for_browser';

function reportBrowserLimitError(original: ApiRequestError): ApiRequestError {
  const failure: ApiError = {
    kind: 'unexpected',
    status: original.error.status,
    code: REPORT_FILE_TOO_LARGE_FOR_BROWSER,
    message: $localize`:@@authoring.reports.download.too-large:This file is too large to download here. Create a report with a smaller scope, or choose another format.`,
    requestId: original.error.requestId,
    retryable: false,
    details: [],
    retryAfterSeconds: null,
  };
  return new ApiRequestError(failure, { cause: original });
}

function isBinaryResponseLimit(error: unknown): error is ApiRequestError {
  if (!(error instanceof ApiRequestError)) return false;
  const cause: unknown = error.cause;
  return (
    error.error.kind === 'network' &&
    error.error.status === 0 &&
    cause instanceof TypeError &&
    cause.message.startsWith('Binary response body exceeds limit of ')
  );
}

type Signalled = { readonly signal?: AbortSignal };
const withSignal = (signal?: AbortSignal): Signalled => (signal ? { signal } : {});

@Injectable({ providedIn: 'root' })
export class ReportsDataService {
  private readonly gateway = inject(ApiGateway);

  listReports(
    projectId: string,
    query: ReportsQuery = {},
    signal?: AbortSignal,
  ): Promise<TestReportListResponse> {
    return this.gateway.call((client) =>
      listTestReports({ client, path: { p: projectId }, query, ...withSignal(signal) }),
    );
  }

  createReport(
    projectId: string,
    body: CreateTestReportRequest,
    idempotencyKey: string,
    signal?: AbortSignal,
  ): Promise<TestReportJobAcceptedDto> {
    return this.gateway.call((client) =>
      createTestReport({
        client,
        path: { p: projectId },
        body,
        headers: { 'Idempotency-Key': idempotencyKey },
        ...withSignal(signal),
      }),
    );
  }

  getJob(projectId: string, jobId: string, signal?: AbortSignal): Promise<TestReportJobDto> {
    return this.gateway.call((client) =>
      getTestReportJob({ client, path: { p: projectId, j: jobId }, ...withSignal(signal) }),
    );
  }

  getReport(
    projectId: string,
    reportId: string,
    signal?: AbortSignal,
  ): Promise<TestReportDetailDto> {
    return this.gateway.call((client) =>
      getTestReport({ client, path: { p: projectId, r: reportId }, ...withSignal(signal) }),
    );
  }

  listShares(
    projectId: string,
    reportId: string,
    query: ReportSharesQuery = {},
    signal?: AbortSignal,
  ): Promise<TestReportShareListResponse> {
    return this.gateway.call((client) =>
      listTestReportShares({
        client,
        path: { p: projectId, r: reportId },
        query,
        ...withSignal(signal),
      }),
    );
  }

  /** The answer carries the only copy of the token; the caller must not store it. */
  createShare(
    projectId: string,
    reportId: string,
    body: CreateTestReportShareRequest,
    signal?: AbortSignal,
  ): Promise<TestReportShareCreatedDto> {
    return this.gateway.call((client) =>
      createTestReportShare({
        client,
        path: { p: projectId, r: reportId },
        body,
        ...withSignal(signal),
      }),
    );
  }

  async revokeShare(
    projectId: string,
    reportId: string,
    shareId: string,
    signal?: AbortSignal,
  ): Promise<void> {
    await this.gateway.call((client) =>
      revokeTestReportShare({
        client,
        path: { p: projectId, r: reportId, s: shareId },
        ...withSignal(signal),
      }),
    );
  }

  /** Anonymous: the token travels in a header, never in the URL. */
  readShared(token: string, signal?: AbortSignal): Promise<SharedTestReportDto> {
    return this.gateway.call((client) =>
      getSharedTestReport({
        client,
        headers: { 'X-Evidgate-Share-Token': token },
        ...withSignal(signal),
      }),
    );
  }

  async downloadReport(
    projectId: string,
    reportId: string,
    format: ReportFormat,
    signal?: AbortSignal,
  ): Promise<ReportFile> {
    const result = await this.gateway
      .callWithResponse((client) =>
        downloadTestReport({
          client,
          path: { p: projectId, r: reportId },
          query: { format },
          parseAs: 'blob',
          headers: { [BINARY_TRANSPORT_HEADER]: binaryTransport(BINARY_RESPONSE) },
          ...withSignal(signal),
        }),
      )
      .catch((error: unknown) => {
        if (isBinaryResponseLimit(error)) throw reportBrowserLimitError(error);
        throw error;
      });
    // The generator types the body from the JSON error shape even for parseAs: 'blob', so the
    // actual value is narrowed instead of asserted.
    const blob: unknown = result.data;
    const filename = dispositionFilename(result.headers.get('Content-Disposition'));
    // The id comes from the URL in either case; the server names the file in lower case.
    if (!(blob instanceof Blob) || filename !== `test-report-${reportId.toLowerCase()}.${format}`)
      throw new Error('Report response is missing its file or fixed server filename');
    if (blob.type !== REPORT_MEDIA_TYPES[format])
      throw new Error('Report response has an unexpected media type');
    return { blob, filename };
  }
}
