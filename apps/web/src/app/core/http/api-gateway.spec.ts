// 09.1.1-T8 (STATUS §6 rows tagged 09.1.1-T8): the gateway's classification edge cases, pinned
// without the network. `api-client.spec.ts` proves the same paths through the real SDK and
// `HttpClient`; these specs isolate one branch each, so a regression names itself:
//
// - a deadline `TimeoutError` (rejected by the operation, or handed back as `result.error` when no
//   response arrived) is the typed `timeout` failure, never a status mapping and never a success;
//   a response whose body merely carries a `TimeoutError` name keeps its status mapping;
// - a rejection or `result.error` without an HTTP response is only a retryable `network`
//   failure when it is a `TypeError`; any other value is a programming error and is re-thrown
//   unchanged (a plain `Error` from `newUuid`, say, must not become a retryable network error);
// - an `AbortError` is re-thrown unchanged, even when the result also carries a response
//   (the abort arrived while the SDK was reading the body — nothing there is a success);
// - a refusal status is never a success value.
//
// 09.7.1-T4 adds the second entry point: `callWithResponse` resolves the body WITH the status and
// the response headers (the policy list's `ETag`, a publish's `201`), and rejects with exactly what
// `call` rejects with — `call` is that method minus the response.

import { TestBed } from '@angular/core/testing';
import type { Client, ErrorEnvelope } from '@evidgate/sdk';

import { isApiRequestError } from './api-error';
import { API_CLIENT } from './api-client';
import { ApiGateway, type CallOptions, type SdkResult } from './api-gateway';
import { QuotaExceededRelay } from './quota-exceeded-relay';
import { UnauthenticatedRelay } from './unauthenticated-relay';

const REQUEST_ID = 'req-t8-1';

const FORBIDDEN: ErrorEnvelope = {
  error: {
    code: 'forbidden',
    message: 'The request is not allowed.',
    request_id: REQUEST_ID,
    retryable: false,
  },
};

const PRECONDITION: ErrorEnvelope = {
  error: {
    code: 'precondition_failed',
    message: 'The row changed since it was read.',
    request_id: REQUEST_ID,
    retryable: false,
    details: [{ path: '/revision_id', reason: 'stale' }],
  },
};

const RATE_LIMITED: ErrorEnvelope = {
  error: {
    code: 'rate_limited',
    message: 'Too many requests.',
    request_id: REQUEST_ID,
    retryable: true,
  },
};

function envelopeResponse(
  status: number,
  envelope: ErrorEnvelope,
  headers: Record<string, string> = {},
): Response {
  return new Response(JSON.stringify(envelope), {
    status,
    headers: { 'Content-Type': 'application/json', ...headers },
  });
}

/** Resolves with whatever a call that must not succeed rejected with. */
async function captureRejection(promise: Promise<unknown>): Promise<unknown> {
  try {
    await promise;
  } catch (cause) {
    return cause;
  }
  throw new Error('expected the call to fail, but it resolved');
}

describe('ApiGateway classification (09.1.1-T8)', () => {
  let gateway: ApiGateway;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [ApiGateway, { provide: API_CLIENT, useValue: {} as Client }],
    });
    gateway = TestBed.inject(ApiGateway);
  });

  describe('a deadline TimeoutError', () => {
    it('rejects with a typed timeout when the operation rejects with it', async () => {
      const timeout = new DOMException('The request timed out.', 'TimeoutError');
      const rejection = await captureRejection(
        gateway.call<SdkResult>(() => Promise.reject(timeout)),
      );

      if (!isApiRequestError(rejection)) {
        throw rejection;
      }
      expect(rejection.error.kind).toBe('timeout');
      expect(rejection.error.status).toBe(0);
      expect(rejection.error.code).toBe('request_timeout');
      expect(rejection.error.retryable).toBe(true);
      expect(rejection.error.retryAfterSeconds).toBeNull();
      expect(rejection.error.requestId).toBeNull();
      expect(rejection.cause).toBe(timeout);
    });

    it('rejects with a typed timeout when it arrives as result.error', async () => {
      const timeout = new DOMException('The request timed out.', 'TimeoutError');
      const rejection = await captureRejection(
        gateway.call<SdkResult>(() => Promise.resolve({ error: timeout })),
      );

      if (!isApiRequestError(rejection)) {
        throw rejection;
      }
      expect(rejection.error.kind).toBe('timeout');
      expect(rejection.error.retryable).toBe(true);
      expect(rejection.cause).toBe(timeout);
    });

    it('does not claim that the server never saw the request', async () => {
      const timeout = new DOMException('The request timed out.', 'TimeoutError');
      const rejection = await captureRejection(
        gateway.call<SdkResult>(() => Promise.reject(timeout)),
      );

      if (!isApiRequestError(rejection)) {
        throw rejection;
      }
      // A timeout says nothing about whether the server saw the request, so the message must not
      // claim that nothing happened (the only thing that makes a fresh key safe).
      expect(rejection.error.kind).not.toBe('network');
      expect(rejection.error.message).toContain('may');
    });

    it('keeps the status mapping for a body that merely looks like a timeout', async () => {
      const envelope = {
        name: 'TimeoutError',
        message: 'The request timed out.',
        error: {
          code: 'upstream_timeout',
          message: 'The upstream service did not answer.',
          request_id: REQUEST_ID,
          retryable: true,
        },
      };
      const rejection = await captureRejection(
        gateway.call<SdkResult>(() =>
          Promise.resolve({ response: envelopeResponse(503, envelope), error: envelope }),
        ),
      );

      if (!isApiRequestError(rejection)) {
        throw rejection;
      }
      // A response arrived, so this is a refusal: the status, the server's code and the request
      // id survive instead of collapsing into the status-0 `timeout` failure. 503 is a status that
      // `kindForStatus` maps on its own, so the kind proves the status path ran.
      expect(rejection.error.kind).toBe('unavailable');
      expect(rejection.error.status).toBe(503);
      expect(rejection.error.code).toBe('upstream_timeout');
      expect(rejection.error.requestId).toBe(REQUEST_ID);
    });
  });

  describe('an error without an HTTP response', () => {
    it('rethrows a non-TypeError error unchanged, not as retryable network', async () => {
      const bug = new Error('newUuid was given an empty namespace');
      const rejection = await captureRejection(
        gateway.call<SdkResult>(() => Promise.resolve({ error: bug })),
      );

      expect(rejection).toBe(bug);
      expect(isApiRequestError(rejection)).toBe(false);
    });

    it('rethrows a non-TypeError rejection of the operation unchanged', async () => {
      const bug = new RangeError('the operation misused the SDK');
      const rejection = await captureRejection(gateway.call<SdkResult>(() => Promise.reject(bug)));

      expect(rejection).toBe(bug);
    });

    it('maps a TypeError without a response to network, keeping it as the cause', async () => {
      const transportFailure = new TypeError('fetch failed');
      const rejection = await captureRejection(
        gateway.call<SdkResult>(() => Promise.resolve({ error: transportFailure })),
      );

      if (!isApiRequestError(rejection)) {
        throw rejection;
      }
      expect(rejection.error.kind).toBe('network');
      expect(rejection.error.status).toBe(0);
      expect(rejection.cause).toBe(transportFailure);
    });
  });

  describe('an AbortError', () => {
    it('rethrows the abort that arrived while the body was being read', async () => {
      const abort = new DOMException('The request was aborted.', 'AbortError');
      const rejection = await captureRejection(
        gateway.call<SdkResult>(() =>
          Promise.resolve({
            // A response arrived, but the SDK was still reading its body when the caller aborted:
            // the partial body is not a success value and is not an `unexpected` status either.
            response: new Response('{"items":[]}', {
              status: 200,
              headers: { 'Content-Type': 'application/json' },
            }),
            error: abort,
          }),
        ),
      );

      expect(rejection).toBe(abort);
      expect(isApiRequestError(rejection)).toBe(false);
    });

    it('rethrows an abort with no response and does not map it to network', async () => {
      const abort = new DOMException('The request was aborted.', 'AbortError');
      const rejection = await captureRejection(
        gateway.call<SdkResult>(() => Promise.resolve({ error: abort })),
      );

      expect(rejection).toBe(abort);
      expect(isApiRequestError(rejection)).toBe(false);
    });

    it('rethrows an abort rejected by the operation before any status mapping', async () => {
      const abort = new DOMException('The request was aborted.', 'AbortError');
      const rejection = await captureRejection(
        gateway.call<SdkResult>(() => Promise.reject(abort)),
      );

      expect(rejection).toBe(abort);
      expect(isApiRequestError(rejection)).toBe(false);
    });
  });

  describe('a refusal status is never a success value', () => {
    it.each([
      { status: 403, envelope: FORBIDDEN, kind: 'forbidden' },
      {
        status: 404,
        envelope: { error: { ...FORBIDDEN.error, code: 'not_found' } },
        kind: 'not_found',
      },
      { status: 412, envelope: PRECONDITION, kind: 'precondition_failed' },
      { status: 429, envelope: RATE_LIMITED, kind: 'rate_limited' },
    ])('$status $kind rejects with the typed failure', async ({ status, envelope, kind }) => {
      const rejection = await captureRejection(
        gateway.call<SdkResult>(() =>
          Promise.resolve({ response: envelopeResponse(status, envelope), error: envelope }),
        ),
      );

      if (!isApiRequestError(rejection)) {
        throw rejection;
      }
      expect(rejection.error.kind).toBe(kind);
      expect(rejection.error.status).toBe(status);
      expect(rejection.error.code).toBe(envelope.error.code);
      expect(rejection.error.requestId).toBe(REQUEST_ID);
    });

    it('throws precondition_failed with the details the dialog needs to reload', async () => {
      const rejection = await captureRejection(
        gateway.call<SdkResult>(() =>
          Promise.resolve({
            response: envelopeResponse(412, PRECONDITION),
            error: PRECONDITION,
          }),
        ),
      );

      if (!isApiRequestError(rejection)) {
        throw rejection;
      }
      expect(rejection.error.details).toHaveLength(1);
      expect(rejection.error.details[0]?.path).toBe('/revision_id');
    });

    it('echoes Retry-After in seconds on a 429', async () => {
      const rejection = await captureRejection(
        gateway.call<SdkResult>(() =>
          Promise.resolve({
            response: envelopeResponse(429, RATE_LIMITED, { 'Retry-After': '120' }),
            error: RATE_LIMITED,
          }),
        ),
      );

      if (!isApiRequestError(rejection)) {
        throw rejection;
      }
      expect(rejection.error.retryAfterSeconds).toBe(120);
    });
  });

  describe('the unauthenticated hook', () => {
    const UNAUTHENTICATED: ErrorEnvelope = {
      error: {
        code: 'session_expired',
        message: 'The session expired.',
        request_id: REQUEST_ID,
        retryable: false,
      },
    };
    let reports: number;

    beforeEach(() => {
      reports = 0;
      TestBed.inject(UnauthenticatedRelay).register(() => {
        reports += 1;
      });
    });

    async function refuse(options?: CallOptions): Promise<unknown> {
      return captureRejection(
        gateway.call<SdkResult>(
          () =>
            Promise.resolve({
              response: envelopeResponse(401, UNAUTHENTICATED),
              error: UNAUTHENTICATED,
            }),
          options,
        ),
      );
    }

    it('reports one 401 and still rejects with the typed failure', async () => {
      const rejection = await refuse();

      expect(reports).toBe(1);
      if (!isApiRequestError(rejection)) {
        throw rejection;
      }
      expect(rejection.error.kind).toBe('unauthenticated');
    });

    it('reports nothing when the caller opts out, which the link pages sign-out uses', async () => {
      const rejection = await refuse({ reportUnauthenticated: false });

      expect(reports).toBe(0);
      expect(isApiRequestError(rejection)).toBe(true);
    });
  });

  describe('the quota hook', () => {
    const QUOTA_EXCEEDED: ErrorEnvelope = {
      error: {
        code: 'quota_exceeded',
        message: 'The billing period has no results left.',
        request_id: REQUEST_ID,
        retryable: true,
      },
    };
    let reports: number;
    let relay: QuotaExceededRelay;

    beforeEach(() => {
      reports = 0;
      relay = TestBed.inject(QuotaExceededRelay);
      relay.register(() => {
        reports += 1;
      });
    });

    /** Runs one refusal and returns it, so both the report and the rejection are observable. */
    async function refuse(
      status: number,
      envelope: ErrorEnvelope,
      options?: CallOptions,
    ): Promise<unknown> {
      return captureRejection(
        gateway.call<SdkResult>(
          () => Promise.resolve({ response: envelopeResponse(status, envelope), error: envelope }),
          options,
        ),
      );
    }

    it('reports one 429 quota_exceeded and still rejects with the typed failure', async () => {
      const rejection = await refuse(429, QUOTA_EXCEEDED);

      expect(reports).toBe(1);
      if (!isApiRequestError(rejection)) {
        throw rejection;
      }
      expect(rejection.error.kind).toBe('rate_limited');
      expect(rejection.error.code).toBe('quota_exceeded');
    });

    it('reports nothing for a 429 rate_limited burst, which is not a quota answer', async () => {
      const rejection = await refuse(429, RATE_LIMITED);

      expect(reports).toBe(0);
      expect(isApiRequestError(rejection)).toBe(true);
    });

    it('reports nothing for a 409 quota_exceeded, which is a per-object counter, not the summary', async () => {
      await refuse(409, QUOTA_EXCEEDED);

      expect(reports).toBe(0);
    });

    it('reports nothing when the caller opts out, which is how the summary read avoids a loop', async () => {
      await refuse(429, QUOTA_EXCEEDED, { reportQuota: false });

      expect(reports).toBe(0);
    });

    it('reports nothing for a 2xx, even one carrying a quota-shaped body', async () => {
      await gateway.call<SdkResult>(() =>
        Promise.resolve({
          data: { metrics: [] },
          response: new Response(JSON.stringify({ metrics: [] }), { status: 200 }),
        }),
      );

      expect(reports).toBe(0);
    });
  });

  describe('a 2xx', () => {
    it('resolves the data of a success result', async () => {
      const value = await gateway.call<SdkResult>(() =>
        Promise.resolve({
          data: { items: [], next_cursor: null },
          response: new Response('{"items":[],"next_cursor":null}', {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
          }),
        }),
      );

      expect(value).toEqual({ items: [], next_cursor: null });
    });

    it('resolves the empty data of a bodyless operation and never undefined', async () => {
      const value = await gateway.call<SdkResult>(() =>
        Promise.resolve({ data: {}, response: new Response(null, { status: 204 }) }),
      );

      expect(value).toEqual({});
    });

    it('never builds an ApiRequestError from a success result', async () => {
      const value = await gateway.call<SdkResult>(() =>
        Promise.resolve({ data: 'ok', response: new Response('ok', { status: 200 }) }),
      );

      expect(value).toBe('ok');
      expect(isApiRequestError(value)).toBe(false);
    });
  });

  // 09.7.1-T4: the policy list's `ETag` is the head revision a later publish quotes in `If-Match`,
  // and a publish's `201`/`200` is "appended" versus "already stored" — neither is in the body, so
  // `callWithResponse` hands back the response itself. Everything it rejects with is exactly what
  // `call` rejects with, because `call` is this method minus the response.
  describe('callWithResponse', () => {
    it('resolves the body with the status and the response headers', async () => {
      const head = '018f0000-0000-7000-8000-0000000000b2';
      const result = await gateway.callWithResponse<SdkResult>(() =>
        Promise.resolve({
          data: { items: [], next_cursor: null },
          response: new Response('{"items":[],"next_cursor":null}', {
            status: 200,
            headers: { 'Content-Type': 'application/json', ETag: `"${head}"` },
          }),
        }),
      );

      expect(result.data).toEqual({ items: [], next_cursor: null });
      expect(result.status).toBe(200);
      expect(result.headers.get('ETag')).toBe(`"${head}"`);
    });

    it('keeps a 201 distinguishable from a 200', async () => {
      const created = await gateway.callWithResponse<SdkResult>(() =>
        Promise.resolve({
          data: { id: 'r-1' },
          response: new Response('{"id":"r-1"}', {
            status: 201,
            headers: { 'Content-Type': 'application/json' },
          }),
        }),
      );

      expect(created.status).toBe(201);
    });

    it('rejects a refusal with the same typed failure call throws', async () => {
      const rejection = await captureRejection(
        gateway.callWithResponse<SdkResult>(() =>
          Promise.resolve({
            response: envelopeResponse(412, PRECONDITION),
            error: PRECONDITION,
          }),
        ),
      );

      if (!isApiRequestError(rejection)) {
        throw rejection;
      }
      expect(rejection.error.kind).toBe('precondition_failed');
      expect(rejection.error.status).toBe(412);
      expect(rejection.error.details).toHaveLength(1);
    });

    it('rethrows a cancellation unchanged, exactly as call does', async () => {
      const abort = new DOMException('The request was aborted.', 'AbortError');
      const rejection = await captureRejection(
        gateway.callWithResponse<SdkResult>(() => Promise.resolve({ error: abort })),
      );

      expect(rejection).toBe(abort);
    });
  });
});
