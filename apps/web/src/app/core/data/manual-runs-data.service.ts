// The manual-run routes: list, create, read a page of cases, record a result, upload evidence files,
// summary, close and bind a release, plus the two single reads the run screens need beside them.
// Only `core` may name an SDK operation, so the stores of the manual-run screens call this service.
// Every write takes the caller's Idempotency-Key, so an identical retry replays instead of repeating.
import { inject, Injectable } from '@angular/core';
import {
  bindManualRunRelease,
  closeManualRun,
  completeManualEvidenceUpload,
  createManualEvidenceUploadUrl,
  createManualRun,
  getArtifactDownloadUrl,
  getEnvironmentRevision,
  getManualRun,
  getManualRunSummary,
  listManualRuns,
  recordManualResult,
  type CompleteResponse,
  type CreateManualRunRequest,
  type DownloadUrlResponse,
  type EnvironmentRevisionDto,
  type ListManualRunsData,
  type ManualEvidenceUploadRequest,
  type ManualResultDto,
  type ManualRunCloseDto,
  type ManualRunCreatedDto,
  type ManualRunDetailDto,
  type ManualRunListResponse,
  type ManualRunOutcomeSummaryDto,
  type ManualRunReleaseDto,
  type RecordManualResultRequest,
  type UploadUrlResponse,
} from '@evidgate/sdk';

import { ApiGateway } from '../http/api-gateway';
import {
  PRESIGNED_UPLOAD,
  type PresignedTransfer,
  type PresignedUploadOutcome,
} from '../http/presigned-upload';

export type ManualRunsQuery = NonNullable<ListManualRunsData['query']>;
/** One page of a run's cases: `limit` 1..200 and the cursor the previous page answered. */
export type ManualRunPageQuery = { readonly cursor?: string; readonly limit?: number };

const keyed = (idempotencyKey: string): { 'Idempotency-Key': string } => ({
  'Idempotency-Key': idempotencyKey,
});

@Injectable({ providedIn: 'root' })
export class ManualRunsDataService {
  private readonly gateway = inject(ApiGateway);
  private readonly transport = inject(PRESIGNED_UPLOAD);

  list(
    projectId: string,
    query: ManualRunsQuery,
    signal: AbortSignal,
  ): Promise<ManualRunListResponse> {
    return this.gateway.call((client) =>
      listManualRuns({ client, path: { p: projectId }, query, signal }),
    );
  }

  create(
    projectId: string,
    body: CreateManualRunRequest,
    idempotencyKey: string,
    signal: AbortSignal,
  ): Promise<ManualRunCreatedDto> {
    return this.gateway.call((client) =>
      createManualRun({
        client,
        path: { p: projectId },
        body,
        headers: keyed(idempotencyKey),
        signal,
      }),
    );
  }

  /** The run header and one page of its cases in run order. */
  get(runId: string, query: ManualRunPageQuery, signal: AbortSignal): Promise<ManualRunDetailDto> {
    return this.gateway.call((client) =>
      getManualRun({ client, path: { r: runId }, query: { ...query }, signal }),
    );
  }

  record(
    runId: string,
    body: RecordManualResultRequest,
    idempotencyKey: string,
    signal: AbortSignal,
  ): Promise<ManualResultDto> {
    return this.gateway.call((client) =>
      recordManualResult({
        client,
        path: { r: runId },
        body,
        headers: keyed(idempotencyKey),
        signal,
      }),
    );
  }

  requestUpload(
    runId: string,
    runCaseId: string,
    body: ManualEvidenceUploadRequest,
    idempotencyKey: string,
    signal: AbortSignal,
  ): Promise<UploadUrlResponse> {
    return this.gateway.call((client) =>
      createManualEvidenceUploadUrl({
        client,
        path: { r: runId, c: runCaseId },
        body,
        headers: keyed(idempotencyKey),
        signal,
      }),
    );
  }

  /** Sends the bytes to the signed URL, outside `HttpClient`; the URL is never kept. */
  send(request: PresignedTransfer): Promise<PresignedUploadOutcome> {
    return this.transport(request);
  }

  complete(
    runId: string,
    runCaseId: string,
    artifactId: string,
    idempotencyKey: string,
    signal: AbortSignal,
  ): Promise<CompleteResponse> {
    return this.gateway.call((client) =>
      completeManualEvidenceUpload({
        client,
        path: { r: runId, c: runCaseId, a: artifactId },
        headers: keyed(idempotencyKey),
        signal,
      }),
    );
  }

  summary(runId: string, signal: AbortSignal): Promise<ManualRunOutcomeSummaryDto> {
    return this.gateway.call((client) =>
      getManualRunSummary({ client, path: { r: runId }, signal }),
    );
  }

  close(runId: string, idempotencyKey: string, signal: AbortSignal): Promise<ManualRunCloseDto> {
    return this.gateway.call((client) =>
      closeManualRun({ client, path: { r: runId }, headers: keyed(idempotencyKey), signal }),
    );
  }

  bind(
    runId: string,
    releaseId: string,
    idempotencyKey: string,
    signal: AbortSignal,
  ): Promise<ManualRunReleaseDto> {
    return this.gateway.call((client) =>
      bindManualRunRelease({
        client,
        path: { r: runId },
        body: { release_id: releaseId },
        headers: keyed(idempotencyKey),
        signal,
      }),
    );
  }

  getEnvironmentRevision(revisionId: string, signal: AbortSignal): Promise<EnvironmentRevisionDto> {
    return this.gateway.call((client) =>
      getEnvironmentRevision({ client, path: { id: revisionId }, signal }),
    );
  }

  /** A short-lived URL on press only; the caller uses it once and never stores or logs it. */
  getArtifactDownloadUrl(artifactId: string, signal: AbortSignal): Promise<DownloadUrlResponse> {
    return this.gateway.call((client) =>
      getArtifactDownloadUrl({ client, path: { a: artifactId }, signal }),
    );
  }
}
