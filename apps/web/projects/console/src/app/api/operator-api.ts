// The one typed client of the operator ingress. Every failure is an ApiRequestError, and a 401 from
// any call ends the session before the caller sees it.

import {
  HttpClient,
  HttpErrorResponse,
  HttpHeaders,
  HttpParams,
  type HttpResponse,
} from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { firstValueFrom, type Observable } from 'rxjs';
import { ApiRequestError, isApiRequestError, type ApiError } from '@web/core/http/api-error';
import { mapApiError, mapTimeoutError } from '@web/core/http/error-mapper';

import {
  readHistoryWire,
  readSessionWire,
  readSettingsWire,
  type OperatorSession,
  type Read,
  type SettingsHistoryPage,
  type SettingsView,
} from './operator-wire';
import { SessionStore } from '../session/session.store';

const BASE = '/internal/operator';
const TIMEOUT_MS = 30_000;
export const HISTORY_PAGE_SIZE = 20;

export interface CurrentSettings {
  readonly view: SettingsView;
  /** The `ETag` to quote in `If-Match` when publishing over this revision. */
  readonly etag: string;
}

@Injectable({ providedIn: 'root' })
export class OperatorApi {
  private readonly http = inject(HttpClient);
  private readonly session = inject(SessionStore);

  /** Reads the session and records it; reading it also extends the idle deadline. */
  async readSession(): Promise<OperatorSession> {
    const response = await this.send(
      this.http.get<unknown>(`${BASE}/session`, { observe: 'response', timeout: TIMEOUT_MS }),
    );
    const session = decode(response, readSessionWire);
    const served = Date.parse(response.headers.get('Date') ?? '');
    this.session.signedIn(session, Number.isFinite(served) ? served : undefined);
    return session;
  }

  async signOut(): Promise<void> {
    await this.send(
      this.http.post(`${BASE}/session/sign-out`, null, {
        observe: 'response',
        timeout: TIMEOUT_MS,
      }),
    );
    this.session.signedOut();
  }

  async readSettings(group: string): Promise<CurrentSettings> {
    const response = await this.send(
      this.http.get<unknown>(settingsPath(group), { observe: 'response', timeout: TIMEOUT_MS }),
    );
    this.recoverSession();
    return current(response);
  }

  async readHistory(group: string, cursor: string | null): Promise<SettingsHistoryPage> {
    let params = new HttpParams().set('limit', HISTORY_PAGE_SIZE);
    if (cursor !== null) params = params.set('cursor', cursor);
    const response = await this.send(
      this.http.get<unknown>(`${settingsPath(group)}/history`, {
        observe: 'response',
        params,
        timeout: TIMEOUT_MS,
      }),
    );
    return decode(response, readHistoryWire);
  }

  /** A route one screen owns, with the same session and failure handling as every other call. */
  async call<T>(
    method: 'GET' | 'POST' | 'PUT',
    path: string,
    read: Read<T>,
    options: {
      readonly body?: unknown;
      readonly etag?: string;
      /** The key of one confirmed change; the server does it once however often it is sent. */
      readonly idempotencyKey?: string;
    } = {},
  ): Promise<{ readonly value: T; readonly etag: string | null }> {
    const { etag, idempotencyKey } = options;
    const response = await this.send(
      this.http.request<unknown>(method, `${BASE}${path}`, {
        body: options.body,
        headers: {
          ...(etag === undefined ? {} : { 'If-Match': etag }),
          ...(idempotencyKey === undefined ? {} : { 'Idempotency-Key': idempotencyKey }),
        },
        observe: 'response',
        timeout: TIMEOUT_MS,
      }),
    );
    if (method === 'GET') this.recoverSession();
    return { value: decode(response, read), etag: response.headers.get('ETag') };
  }

  /**
   * Publishes the whole field object over the revision `etag` names. A secret slot left out of
   * `secrets` keeps what it has; the values are sent once and never held here.
   */
  async publish(
    group: string,
    fields: Readonly<Record<string, unknown>>,
    etag: string,
    secrets?: Readonly<Record<string, string>>,
  ): Promise<CurrentSettings> {
    const response = await this.send(
      this.http.put<unknown>(settingsPath(group), secrets ? { fields, secrets } : { fields }, {
        observe: 'response',
        headers: new HttpHeaders({ 'If-Match': etag }),
        timeout: TIMEOUT_MS,
      }),
    );
    return current(response);
  }

  /** The entry check failed but reads answer now; without the session no deadline is running. */
  private recoverSession(): void {
    if (this.session.state().status !== 'unknown') return;
    void this.readSession().catch((failure: unknown) => {
      if (!isApiRequestError(failure)) throw failure;
    });
  }

  private async send<T>(request: Observable<HttpResponse<T>>): Promise<HttpResponse<T>> {
    try {
      const response = await firstValueFrom(request);
      this.session.active();
      return response;
    } catch (failure) {
      if (!(failure instanceof HttpErrorResponse)) throw failure;
      const error = toApiError(failure);
      if (error.kind === 'unauthenticated') this.session.lost();
      // A refusal was answered behind the session, so it moved the idle deadline too. No answer, or
      // a server fault that may never have reached the session, does not.
      else if (failure.status >= 400 && failure.status < 500) this.session.active();
      throw new ApiRequestError(error, { cause: failure });
    }
  }
}

function settingsPath(group: string): string {
  return `${BASE}/settings/${encodeURIComponent(group)}`;
}

function toApiError(failure: HttpErrorResponse): ApiError {
  const cause: unknown = failure.error;
  if (cause instanceof DOMException && cause.name === 'TimeoutError') return mapTimeoutError();
  return mapApiError({ status: failure.status, body: cause, headers: failure.headers });
}

function current(response: HttpResponse<unknown>): CurrentSettings {
  const view = decode(response, readSettingsWire);
  const etag = response.headers.get('ETag');
  if (etag === null) throw unreadable(response.status);
  return { view, etag };
}

function decode<T>(response: HttpResponse<unknown>, read: (value: unknown) => T): T {
  try {
    return read(response.body);
  } catch {
    throw unreadable(response.status);
  }
}

function unreadable(status: number): ApiRequestError {
  return new ApiRequestError(unreadableAnswer(status));
}

/** A 2xx answer the console cannot use. */
export function unreadableAnswer(status: number): ApiError {
  return {
    kind: 'unexpected',
    status,
    code: 'invalid_response',
    message: $localize`:@@console.error.invalid-response:The server answer could not be read.`,
    requestId: null,
    retryable: false,
    details: [],
    retryAfterSeconds: null,
  };
}
