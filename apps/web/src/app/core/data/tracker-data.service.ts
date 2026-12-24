// The Jira Cloud / Linear connection routes of one project. Every refusal the page distinguishes
// (missing permission, reauth, selection, throttle) is classified here so no component branches on
// a status or a server code string; the consent URL is allowlisted before a page may follow it.
import { HttpClient } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import {
  authorizeTrackerConnection,
  authorizeTrackerWrite,
  disconnectTrackerConnection,
  getTrackerSyncStatus,
  importTrackerIssues,
  listTrackerConnections,
  listTrackerImportResources,
  previewTrackerImport,
  requestTrackerSync,
  type TrackerAuthorizeResponse,
  type TrackerConnectionDto,
  type TrackerConnectionListResponse,
  type TrackerImportPreviewResponse,
  type TrackerImportRequest,
  type TrackerImportResponse,
  type TrackerResourceResponse,
  type TrackerSyncStatusDto,
  withdrawTrackerWrite,
} from '@evidgate/sdk';
import { ApiGateway } from '../http/api-gateway';
import { ApiRequestError } from '../http/api-error';
import { createHttpClientFetch } from '../http/http-client-fetch';
import { trackerConsentUrl, type TrackerProviderId } from './tracker-consent-url';
import { TrackerRequestError } from './tracker-refusal';

export type { TrackerProviderId };
export type {
  TrackerConnectionDto,
  TrackerImportPreviewResponse,
  TrackerImportRequest,
  TrackerImportResponse,
  TrackerResourceResponse,
  TrackerSyncStatusDto,
};
export {
  classifyTrackerRefusal,
  trackerRefusalOf,
  TrackerRequestError,
  type TrackerRefusal,
  type TrackerRefusalKind,
} from './tracker-refusal';
export {
  knownSyncReason,
  TRACKER_IMPORT_STOP_REASONS,
  TRACKER_SYNC_REASONS,
} from './tracker-reasons';

/** The authorize answer with the consent URL already allowlisted (null when it is not safe). */
export interface TrackerAuthorization {
  readonly authorizationUrl: string | null;
  readonly expiresAt: string;
}

type Signalled = { readonly signal?: AbortSignal };
const withSignal = (signal?: AbortSignal): Signalled => (signal ? { signal } : {});

/**
 * The server may take up to 45 s to list resources or read an import page; the shared 30 s
 * deadline would drop either answer.
 */
const TRACKER_CALL_DEADLINE_MS = 55_000;

@Injectable({ providedIn: 'root' })
export class TrackerDataService {
  private readonly gateway = inject(ApiGateway);
  private readonly slowFetch = createHttpClientFetch(inject(HttpClient), {
    timeoutMs: TRACKER_CALL_DEADLINE_MS,
  });

  async listConnections(
    projectId: string,
    signal?: AbortSignal,
  ): Promise<TrackerConnectionListResponse> {
    const page = await this.refusing(() =>
      this.gateway.call((client) =>
        listTrackerConnections({ client, path: { p: projectId }, ...withSignal(signal) }),
      ),
    );
    return page;
  }

  /**
   * Starts a consent. Idempotency-Key exempt: a retry mints a fresh consent and stores nothing, so
   * no key is sent. The returned URL is null when the server's address fails the host allowlist.
   */
  async authorize(
    projectId: string,
    provider: TrackerProviderId,
    signal?: AbortSignal,
  ): Promise<TrackerAuthorization> {
    const answer: TrackerAuthorizeResponse = await this.refusing(() =>
      this.gateway.call((client) =>
        authorizeTrackerConnection({
          client,
          path: { p: projectId, provider },
          ...withSignal(signal),
        }),
      ),
    );
    return {
      authorizationUrl: trackerConsentUrl(provider, answer.authorization_url),
      expiresAt: answer.expires_at,
    };
  }

  /**
   * Starts the consent that lets an active connection create issues. Idempotency-Key exempt, like
   * the read consent: a retry mints a fresh consent and stores nothing. The URL is allowlisted for
   * the named provider (the caller holds it from the connection list), so a foreign address
   * answers null and a page never navigates to it.
   */
  async authorizeWrite(
    projectId: string,
    connectionId: string,
    provider: TrackerProviderId,
    signal?: AbortSignal,
  ): Promise<TrackerAuthorization> {
    const answer: TrackerAuthorizeResponse = await this.refusing(() =>
      this.gateway.call((client) =>
        authorizeTrackerWrite({
          client,
          path: { p: projectId, c: connectionId },
          ...withSignal(signal),
        }),
      ),
    );
    return {
      authorizationUrl: trackerConsentUrl(provider, answer.authorization_url),
      expiresAt: answer.expires_at,
    };
  }

  /**
   * Withdraws the write consent under one key; the stored access is erased and the connection
   * needs authorising again before it can read. Resolves on 204.
   */
  async withdrawWrite(
    projectId: string,
    connectionId: string,
    idempotencyKey: string,
    signal?: AbortSignal,
  ): Promise<void> {
    await this.refusing(() =>
      this.gateway.call((client) =>
        withdrawTrackerWrite({
          client,
          path: { p: projectId, c: connectionId },
          headers: { 'Idempotency-Key': idempotencyKey },
          ...withSignal(signal),
        }),
      ),
    );
  }

  /** Marks the connection disconnected and clears its tokens; the tracker itself is not called. */
  async disconnect(
    projectId: string,
    connectionId: string,
    idempotencyKey: string,
    signal?: AbortSignal,
  ): Promise<void> {
    await this.refusing(() =>
      this.gateway.call((client) =>
        disconnectTrackerConnection({
          client,
          path: { p: projectId, c: connectionId },
          headers: { 'Idempotency-Key': idempotencyKey },
          ...withSignal(signal),
        }),
      ),
    );
  }

  listResources(
    projectId: string,
    connectionId: string,
    signal?: AbortSignal,
  ): Promise<TrackerResourceResponse> {
    return this.refusing(() =>
      this.gateway.call((client) =>
        listTrackerImportResources({
          client,
          fetch: this.slowFetch,
          path: { p: projectId, c: connectionId },
          ...withSignal(signal),
        }),
      ),
    );
  }

  previewImport(
    projectId: string,
    connectionId: string,
    body: TrackerImportRequest,
    signal?: AbortSignal,
  ): Promise<TrackerImportPreviewResponse> {
    return this.refusing(() =>
      this.gateway.call((client) =>
        previewTrackerImport({
          client,
          fetch: this.slowFetch,
          path: { p: projectId, c: connectionId },
          body,
          ...withSignal(signal),
        }),
      ),
    );
  }

  importIssues(
    projectId: string,
    connectionId: string,
    body: TrackerImportRequest,
    signal?: AbortSignal,
  ): Promise<TrackerImportResponse> {
    return this.refusing(() =>
      this.gateway.call((client) =>
        importTrackerIssues({
          client,
          fetch: this.slowFetch,
          path: { p: projectId, c: connectionId },
          body,
          ...withSignal(signal),
        }),
      ),
    );
  }

  requestSync(
    projectId: string,
    connectionId: string,
    idempotencyKey: string,
    signal?: AbortSignal,
  ): Promise<TrackerSyncStatusDto> {
    return this.refusing(() =>
      this.gateway.call((client) =>
        requestTrackerSync({
          client,
          path: { p: projectId, c: connectionId },
          headers: { 'Idempotency-Key': idempotencyKey },
          ...withSignal(signal),
        }),
      ),
    );
  }

  getSyncStatus(
    projectId: string,
    connectionId: string,
    signal?: AbortSignal,
  ): Promise<TrackerSyncStatusDto> {
    return this.refusing(() =>
      this.gateway.call((client) =>
        getTrackerSyncStatus({
          client,
          path: { p: projectId, c: connectionId },
          ...withSignal(signal),
        }),
      ),
    );
  }

  /** Rethrows every API refusal as the classified `TrackerRequestError`; aborts pass unchanged. */
  private async refusing<T>(call: () => Promise<T>): Promise<T> {
    try {
      return await call();
    } catch (error: unknown) {
      if (error instanceof ApiRequestError) {
        throw new TrackerRequestError(error.error, { cause: error });
      }
      throw error;
    }
  }
}
