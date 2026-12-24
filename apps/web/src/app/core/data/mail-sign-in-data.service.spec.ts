import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import {
  HttpTestingController,
  provideHttpClientTesting,
  type TestRequest,
} from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { isApiRequestError } from '../http/api-error';
import { provideApi } from '../http/api-client';
import { UnauthenticatedRelay } from '../http/unauthenticated-relay';
import { MailSignInDataService } from './mail-sign-in-data.service';

const TOKEN = ['synthetic', 'link', 'token'].join('-');

function errorEnvelope(code: string): string {
  return JSON.stringify({
    error: { code, message: 'Synthetic refusal.', request_id: 'req-mail-1', retryable: true },
  });
}

describe('MailSignInDataService', () => {
  let service: MailSignInDataService;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideRouter([]),
        provideApi(`${location.origin}/v1`),
        provideHttpClientTesting(),
        { provide: PlatformLocation, useClass: BrowserPlatformLocation },
      ],
    });
    service = TestBed.inject(MailSignInDataService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    http.verify();
    TestBed.resetTestingModule();
  });

  async function take(method: string, path: string): Promise<TestRequest> {
    let found: TestRequest | undefined;
    await vi.waitFor(() => {
      const requests = http.match(
        (request) => request.method === method && new URL(request.url).pathname.endsWith(path),
      );
      found = requests[0];
      expect(found).toBeDefined();
    });
    if (!found) throw new Error('Generated request did not arrive');
    return found;
  }

  it('requests a link with the address only in the POST body', async () => {
    const pending = service.requestLink('member@example.test');
    const request = await take('POST', '/auth/magic-link/request');

    expect(new URL(request.request.url).pathname).toBe('/v1/auth/magic-link/request');
    expect(request.request.body).toBe(JSON.stringify({ email: 'member@example.test' }));
    request.flush('{}', {
      status: 202,
      statusText: 'Accepted',
      headers: { 'Content-Type': 'application/json' },
    });
    await expect(pending).resolves.toBeUndefined();
  });

  it('verifies a token only in the POST body, never in the URL', async () => {
    const pending = service.verifyLink(TOKEN);
    const request = await take('POST', '/auth/magic-link/verify');

    expect(new URL(request.request.urlWithParams).pathname).toBe('/v1/auth/magic-link/verify');
    expect(request.request.urlWithParams).not.toContain(TOKEN);
    expect(request.request.body).toBe(JSON.stringify({ token: TOKEN }));
    request.flush(null, { status: 204, statusText: 'No Content' });
    await expect(pending).resolves.toBeUndefined();
  });

  it('stages an invite token only in the POST body', async () => {
    const pending = service.stageInvite(TOKEN);
    const request = await take('POST', '/auth/invite-token');

    expect(new URL(request.request.urlWithParams).pathname).toBe('/v1/auth/invite-token');
    expect(request.request.urlWithParams).not.toContain(TOKEN);
    expect(request.request.body).toBe(JSON.stringify({ invite_token: TOKEN }));
    request.flush(null, { status: 204, statusText: 'No Content' });
    await expect(pending).resolves.toBeUndefined();
  });

  it('maps a 401 verify refusal to unauthenticated token_invalid', async () => {
    const pending = service.verifyLink(TOKEN);
    const request = await take('POST', '/auth/magic-link/verify');
    request.flush(errorEnvelope('token_invalid'), {
      status: 401,
      statusText: 'Unauthorized',
      headers: { 'Content-Type': 'application/json' },
    });

    const error: unknown = await pending.catch((cause: unknown) => cause);
    expect(isApiRequestError(error)).toBe(true);
    if (!isApiRequestError(error)) throw error;
    expect(error.error.kind).toBe('unauthenticated');
    expect(error.error.code).toBe('token_invalid');
  });

  it('keeps the 403 verify codes account_disabled and no_membership', async () => {
    for (const code of ['account_disabled', 'no_membership']) {
      const pending = service.verifyLink(TOKEN);
      const request = await take('POST', '/auth/magic-link/verify');
      request.flush(errorEnvelope(code), {
        status: 403,
        statusText: 'Forbidden',
        headers: { 'Content-Type': 'application/json' },
      });

      const error: unknown = await pending.catch((cause: unknown) => cause);
      if (!isApiRequestError(error)) throw error;
      expect(error.error.kind).toBe('forbidden');
      expect(error.error.code).toBe(code);
    }
  });

  it('carries Retry-After on a 429 verify refusal and a 503 unavailable', async () => {
    const limited = service.verifyLink(TOKEN);
    const limitedRequest = await take('POST', '/auth/magic-link/verify');
    limitedRequest.flush(errorEnvelope('rate_limited'), {
      status: 429,
      statusText: 'Too Many Requests',
      headers: { 'Content-Type': 'application/json', 'Retry-After': '120' },
    });
    const limitedError: unknown = await limited.catch((cause: unknown) => cause);
    if (!isApiRequestError(limitedError)) throw limitedError;
    expect(limitedError.error.kind).toBe('rate_limited');
    expect(limitedError.error.retryAfterSeconds).toBe(120);

    const unavailable = service.requestLink('member@example.test');
    const unavailableRequest = await take('POST', '/auth/magic-link/request');
    unavailableRequest.flush(errorEnvelope('unavailable'), {
      status: 503,
      statusText: 'Service Unavailable',
      headers: { 'Content-Type': 'application/json', 'Retry-After': '30' },
    });
    const unavailableError: unknown = await unavailable.catch((cause: unknown) => cause);
    if (!isApiRequestError(unavailableError)) throw unavailableError;
    expect(unavailableError.error.kind).toBe('unavailable');
    expect(unavailableError.error.retryAfterSeconds).toBe(30);
  });

  it('ends the server session with POST /auth/logout', async () => {
    const pending = service.endServerSession();
    const request = await take('POST', '/auth/logout');

    expect(new URL(request.request.url).pathname).toBe('/v1/auth/logout');
    request.flush(null, { status: 204, statusText: 'No Content' });
    await expect(pending).resolves.toBeUndefined();
  });

  it('treats a 401 sign-out as already signed out and never notifies the session relay', async () => {
    let notified = 0;
    TestBed.inject(UnauthenticatedRelay).register(() => {
      notified += 1;
    });

    const pending = service.endServerSession();
    const request = await take('POST', '/auth/logout');
    request.flush(errorEnvelope('session_expired'), {
      status: 401,
      statusText: 'Unauthorized',
      headers: { 'Content-Type': 'application/json' },
    });

    await expect(pending).resolves.toBeUndefined();
    expect(notified).toBe(0);
  });

  it('still rejects a sign-out the server refuses for another reason', async () => {
    const pending = service.endServerSession();
    const request = await take('POST', '/auth/logout');
    request.flush(errorEnvelope('unavailable'), {
      status: 503,
      statusText: 'Service Unavailable',
      headers: { 'Content-Type': 'application/json', 'Retry-After': '10' },
    });

    const error: unknown = await pending.catch((cause: unknown) => cause);
    if (!isApiRequestError(error)) throw error;
    expect(error.error.kind).toBe('unavailable');
  });
});
