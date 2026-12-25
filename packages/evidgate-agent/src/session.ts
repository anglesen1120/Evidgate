// Sign-in: a new assertion is exchanged for a 15-minute token, renewed before it ends and once after a
// 401. The token lives in memory only.
import type { KeyObject } from 'node:crypto';

import { CliError, redact, ResponseReadError } from '@evidgate/cli/shared';
import { exchangeAgentToken, isErrorEnvelope, type Client } from '@evidgate/sdk';

import { signAssertion } from './assertion.js';
import type { Clock } from './clock.js';
import { passingSecret, tokenSecret } from './redaction.js';

/** What a route answered; `response` is absent when no answer arrived. */
export interface Reply {
  readonly data?: unknown;
  readonly error?: unknown;
  readonly response?: Response | undefined;
}

export interface Session {
  /**
   * The token for a caller that sends its own requests.
   * @throws {CliError} when no token can be had now or the identity is refused.
   */
  token(signal: AbortSignal): Promise<string>;
  /** The server refused the token; the next call signs in again. */
  forget(): void;
  /** Exchanges now. Answers the route's reply, so a caller can tell an outage from a success. */
  signIn(signal: AbortSignal): Promise<Reply>;
  /**
   * Runs `operation` with the agent's token. A sign-in that fails without refusing the identity is
   * answered as the call's own reply. `renewWithinMs` limits a renewal the old token can do without,
   * so a slow sign-in leaves time for the operation.
   * @throws {CliError} when the server no longer accepts this identity.
   */
  call(
    operation: (headers: AuthHeaders) => Promise<Reply>,
    signal: AbortSignal,
    renewWithinMs?: number,
  ): Promise<Reply>;
}

export interface AuthHeaders {
  readonly Authorization: string;
}

export interface SessionOptions {
  readonly client: Client;
  readonly identityId: string;
  readonly key: KeyObject;
  readonly clock: Clock;
  readonly requestTimeoutMs?: number;
}

/** A token is renewed at this age and used no longer than the second one. */
export const renewAfterMs = 10 * 60_000;
export const tokenLifeMs = 14.5 * 60_000;
export const requestTimeoutMs = 30_000;

/**
 * One exchange of a fresh assertion. Answers that may pass later are returned; a refusal of the
 * identity and an answer the contract does not describe stop the agent.
 */
async function exchange(
  options: SessionOptions,
  signal: AbortSignal,
  timeoutMs: number | undefined,
): Promise<Reply> {
  const { client, identityId, key, clock } = options;
  const issuedAt = Math.floor(clock.wall() / 1000);
  const assertion = signAssertion({ key, identityId, issuedAt });
  passingSecret(assertion);
  const reply = await answered(
    exchangeAgentToken({ client, body: { assertion }, signal: bounded(signal, timeoutMs) }),
  );
  const status = reply.response?.status;
  if (status === undefined || status === 200 || status === 429 || status >= 500) {
    return reply;
  }
  if (status === 401) {
    throw refusedIdentity(reply.error);
  }
  throw new CliError(`the token exchange answered ${status}`, { code: 'contract_violation' });
}

export function createSession(options: SessionOptions): Session {
  const { clock } = options;
  let token: { readonly value: string; readonly since: number } | undefined;

  async function signIn(signal: AbortSignal, timeoutMs = options.requestTimeoutMs): Promise<Reply> {
    const since = clock.elapsed();
    const reply = await exchange(options, signal, timeoutMs);
    if (reply.response?.status === 200) {
      token = { value: tokenOf(reply.data), since };
    }
    return reply;
  }

  /** The reply of a failed exchange, or undefined when `token` can be used. */
  async function ensureToken(
    signal: AbortSignal,
    renewWithinMs: number | undefined,
  ): Promise<Reply | undefined> {
    const age = token === undefined ? Number.POSITIVE_INFINITY : clock.elapsed() - token.since;
    if (age < renewAfterMs) {
      return undefined;
    }
    const reply = await signIn(signal, age < tokenLifeMs ? renewWithinMs : undefined);
    // A renewal that could not be made leaves the old token to serve for what is left of its life.
    return reply.response?.status === 200 || age < tokenLifeMs ? undefined : reply;
  }

  async function attempt(
    operation: (headers: AuthHeaders) => Promise<Reply>,
    signal: AbortSignal,
    renewWithinMs: number | undefined,
  ): Promise<Reply> {
    const failed = await ensureToken(signal, renewWithinMs);
    if (failed !== undefined) {
      return failed;
    }
    return answered(operation({ Authorization: `Bearer ${token?.value ?? ''}` }));
  }

  return {
    signIn,
    async token(signal) {
      const failed = await ensureToken(signal, undefined);
      if (failed !== undefined || token === undefined) {
        throw new CliError('the agent could not sign in', { code: 'sign_in_unavailable' });
      }
      return token.value;
    },
    forget() {
      token = undefined;
    },
    async call(operation, signal, renewWithinMs) {
      const first = await attempt(operation, signal, renewWithinMs);
      if (first.response?.status !== 401) {
        return first;
      }
      const code = errorCode(first.error);
      if (code === 'identity_revoked' || code === 'identity_expired') {
        throw refusedIdentity(first.error);
      }
      token = undefined;
      const second = await attempt(operation, signal, renewWithinMs);
      if (second.response?.status === 401) {
        throw refusedIdentity(second.error);
      }
      return second;
    },
  };
}

/** An answer cut off while it was read is a lost answer, not a verdict. */
async function answered(sent: Promise<Reply>): Promise<Reply> {
  try {
    return await sent;
  } catch (error) {
    if (error instanceof ResponseReadError) {
      return {};
    }
    throw error;
  }
}

/** A request is bounded in time and ends with the caller's signal. */
export function bounded(signal: AbortSignal, timeoutMs: number = requestTimeoutMs): AbortSignal {
  // `timeout` throws on a fraction, and a limit derived from the lease can be one.
  return AbortSignal.any([signal, AbortSignal.timeout(Math.ceil(timeoutMs))]);
}

const codePattern = /^[a-z][a-z0-9_]{0,63}$/;
const requestIdPattern = /^[A-Za-z0-9:_-]{1,64}$/;

/** The error code of an envelope, only in the shape a code has; a server that echoes a secret is masked. */
export function errorCode(error: unknown): string | undefined {
  return isErrorEnvelope(error) && codePattern.test(error.error.code)
    ? redact(error.error.code)
    : undefined;
}

export function requestId(error: unknown): string | undefined {
  return isErrorEnvelope(error) && requestIdPattern.test(error.error.request_id)
    ? redact(error.error.request_id)
    : undefined;
}

function refusedIdentity(error: unknown): CliError {
  const code = errorCode(error);
  const details = { hint: 'the agent stops; no retry will help' };
  if (code === 'identity_revoked') {
    return new CliError('the service identity was revoked', { code, ...details });
  }
  if (code === 'identity_expired') {
    return new CliError('the service identity has expired', { code, ...details });
  }
  return new CliError('the server does not accept this agent', {
    code: 'sign_in_refused',
    hint: "check identity_id, key_file and this host's clock",
  });
}

function tokenOf(data: unknown): string {
  const value = (data as { readonly token?: unknown } | null | undefined)?.token;
  if (typeof value !== 'string' || value.length === 0) {
    throw new CliError('the token exchange answered without a token', {
      code: 'contract_violation',
    });
  }
  tokenSecret(value);
  return value;
}
