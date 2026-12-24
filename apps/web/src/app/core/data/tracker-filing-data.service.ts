// The filing routes of one project: preview what would be sent, create it under one key, read a
// filing, and find its issue URL. Refusals leave here as a classified `TrackerFilingError` so the
// dialog never reads a status or a server code string.
import { inject, Injectable } from '@angular/core';
import {
  createTrackerIssue,
  getTrackerIssue,
  listTrackerBugs,
  previewTrackerIssue,
  type TrackerIssueCreateRequest,
  type TrackerIssueCreateResponse,
  type TrackerIssueOperationDto,
  type TrackerIssuePreviewDto,
  type TrackerIssuePreviewRequest,
  type TrackerIssueSourceDto,
} from '@evidgate/sdk';
import { ApiGateway } from '../http/api-gateway';
import { ApiRequestError, isApiRequestError } from '../http/api-error';
import { classifyFilingRefusal, type FilingRefusal } from './tracker-filing-refusal';

/** What preview and create send: the connection and the failed source. */
export interface FilingSourceBody {
  readonly connectionId: string;
  readonly source: TrackerIssueSourceDto;
}

/** The create answer carries `already_filed`; a read carries none (use `'already_filed' in`). */
export type FilingOperation = TrackerIssueOperationDto | TrackerIssueCreateResponse;

/** A filing call refused by the server, or left without an answer, with its classification. */
export class TrackerFilingError extends ApiRequestError {
  readonly refusal: FilingRefusal;

  constructor(error: ApiRequestError) {
    super(error.error, { cause: error });
    this.name = 'TrackerFilingError';
    this.refusal = classifyFilingRefusal(error.error);
  }
}

const ISSUE_LOOKUP_PAGE = 20;

/** True when the URL is an absolute https address; the server already allowlisted it. */
export function usableIssueUrl(raw: string | null): string | null {
  if (raw === null) return null;
  try {
    const url = new URL(raw);
    return url.protocol === 'https:' ? url.href : null;
  } catch {
    return null;
  }
}

/** The issue URL of one filing, or null: only the server-checked URL of the matching row counts. */
function matchIssueUrl(
  items: readonly { tracker_item_id: string; url: string | null }[],
  trackerItemId: string,
): string | null {
  return usableIssueUrl(items.find((item) => item.tracker_item_id === trackerItemId)?.url ?? null);
}

@Injectable({ providedIn: 'root' })
export class TrackerFilingDataService {
  private readonly gateway = inject(ApiGateway);

  preview(
    projectId: string,
    body: FilingSourceBody,
    signal?: AbortSignal,
  ): Promise<TrackerIssuePreviewDto> {
    const request: TrackerIssuePreviewRequest = {
      connection_id: body.connectionId,
      source: body.source,
    };
    return this.filing(() =>
      this.gateway.call((client) =>
        previewTrackerIssue({
          client,
          path: { p: projectId },
          body: request,
          ...(signal ? { signal } : {}),
        }),
      ),
    );
  }

  create(
    projectId: string,
    body: FilingSourceBody,
    contentHash: string,
    idempotencyKey: string,
    signal?: AbortSignal,
  ): Promise<TrackerIssueCreateResponse> {
    const request: TrackerIssueCreateRequest = {
      connection_id: body.connectionId,
      source: body.source,
      content_hash: contentHash,
    };
    return this.filing(() =>
      this.gateway.call((client) =>
        createTrackerIssue({
          client,
          path: { p: projectId },
          body: request,
          headers: { 'Idempotency-Key': idempotencyKey },
          ...(signal ? { signal } : {}),
        }),
      ),
    );
  }

  read(
    projectId: string,
    operationId: string,
    signal?: AbortSignal,
  ): Promise<TrackerIssueOperationDto> {
    return this.filing(() =>
      this.gateway.call((client) =>
        getTrackerIssue({
          client,
          path: { p: projectId, operationId },
          ...(signal ? { signal } : {}),
        }),
      ),
    );
  }

  /**
   * Finds the issue URL of a filing through the bug list (the only route that serves one), matching
   * the row by its tracker item id. Any failure answers null: the issue key stays readable as text.
   */
  async issueUrl(
    projectId: string,
    issueKey: string,
    trackerItemId: string | null,
    signal?: AbortSignal,
  ): Promise<string | null> {
    if (trackerItemId === null || issueKey === '') return null;
    try {
      const page = await this.gateway.call((client) =>
        listTrackerBugs({
          client,
          path: { p: projectId },
          query: { q: issueKey, limit: ISSUE_LOOKUP_PAGE },
          ...(signal ? { signal } : {}),
        }),
      );
      return matchIssueUrl(page.items, trackerItemId);
    } catch {
      return null;
    }
  }

  /** Rethrows an API refusal as `TrackerFilingError`; an abort and a bug pass unchanged. */
  private async filing<T>(call: () => Promise<T>): Promise<T> {
    try {
      return await call();
    } catch (cause: unknown) {
      if (isApiRequestError(cause)) throw new TrackerFilingError(cause);
      throw cause;
    }
  }
}
