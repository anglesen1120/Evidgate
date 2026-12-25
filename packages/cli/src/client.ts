// The one SDK client every command uses. The base URL is the validated `EVIDGATE_API_URL`
// plus the `/v1` version prefix, the bearer is the token from `getToken()` — omitted for the
// ingest exchange, which carries the credential in the body instead — and `redirect: 'error'`
// stops the generated client from following a redirect to a host the operator never
// configured. `fetchImpl` is an injected seam so a spec can stub transport without a network
// call.
import { createClient, type Client } from '@evidgate/sdk';

import { boundedResponse, maxResponseBytes, ResponseReadError } from './boundedResponse.js';
import { CliError } from './errors.js';
import type { ResolvedConfig } from './config.js';
import { registerSecret } from './redact.js';
import { assertRequestBodyWithinCap, wireBody } from './requestCaps.js';

/**
 * The API version prefix every SDK operation path is relative to. The openapi document
 * declares `servers: - url: /v1`, and the generated operations carry only the path after
 * it (`/ci/token`, `/projects/{p}/manifests`). `EVIDGATE_API_URL` is the API root WITHOUT
 * the version (contracts/cli.md §3), so the client appends it here; a value that already
 * ends in `/v1` therefore yields `/v1/v1`.
 */
const API_VERSION_PREFIX = '/v1';

// An abort reaches the transport only while the Request it was handed is alive: once collected,
// a stalled answer ignores both the caller's signal and its timeout. Each answer holds its own.
const requestOfAnswer = new WeakMap<Response, Request>();

export function createApiClient(
  config: Pick<ResolvedConfig, 'apiUrl'>,
  token?: string,
  fetchImpl: typeof fetch = fetch,
  responseCap: number = maxResponseBytes,
  // A program with its own routes names their caps; the CLI's table covers the CLI's sends.
  bodyCaps?: Readonly<Record<string, number>>,
): Client {
  const headers: Record<string, string> = {};
  if (token !== undefined) {
    // The bearer is registered so an error message that embeds it is still redacted (SEC6).
    registerSecret(token);
    headers.Authorization = `Bearer ${token}`;
  }
  const client = createClient({
    baseUrl: `${config.apiUrl}${API_VERSION_PREFIX}`,
    headers,
    redirect: 'error',
    // Without a JSON content type the client would hand back the unread body stream, and the
    // cap only fires on a read. Reading it as JSON keeps every ordinary answer under the cap;
    // `gate` asks for the stream explicitly and applies its own cap.
    parseAs: 'json',
    // The generated client spreads per-call options after the config, so a caller could
    // re-enable redirects. Rebuild the Request with `redirect: 'error'` on every call,
    // whatever the caller passed, so no request can follow a redirect. Every answer then goes
    // through the byte cap, so no command can buffer an unbounded body.
    fetch: async (input, init) => {
      const request = new Request(input, { ...init, redirect: 'error' });
      const response = boundedResponse(await fetchImpl(request), responseCap);
      requestOfAnswer.set(response, request);
      return response;
    },
  });
  // Every body is measured before the request is sent; a CliError thrown here is rethrown
  // by the error interceptor below, so nothing reaches the network and no retry is attempted.
  client.interceptors.request.use((request, options) => {
    assertRequestBodyWithinCap(options.method, options.url, wireBody(options), bodyCaps);
    return request;
  });
  // The generated client turns a body-read failure into a returned error next to the response
  // it was reading. A failure on a 2xx answer can never be an answer, so it is rethrown; on an
  // error status the error is returned, keeping the status mapping and retry policy unchanged.
  client.interceptors.error.use((error, response) => {
    if (error instanceof ResponseReadError) {
      if (response?.ok === true) {
        throw error;
      }
      return error;
    }
    if (error instanceof CliError) {
      throw error;
    }
    return error;
  });
  return client;
}
