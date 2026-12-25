import { createPrivateKey, randomUUID, sign, type KeyObject } from 'node:crypto';

import { CliError } from '@evidgate/cli/shared';
import { claimJob } from '@evidgate/sdk';
import { beforeEach, describe, expect, it } from 'vitest';

import {
  identityId,
  privateKeyOf,
  useAgentDouble,
  type AgentDouble,
} from './agentFixture.testing.js';
import { ecKey, type GeneratedKey } from './agentKeys.testing.js';
import { signAssertion } from './assertion.js';
import { isRecord } from './claim.js';
import { createAgentClient } from './client.js';
import type { FakeApi } from './fakeApi.testing.js';
import { createSession, renewAfterMs, type Reply, type Session } from './session.js';

const audience = 'urn:evidgate:agents:token';
const assertionPath = '/v1/agents/token';

function ownAssertion(
  header: Readonly<Record<string, unknown>>,
  claims: Readonly<Record<string, unknown>>,
  key: KeyObject,
): string {
  const part = (value: unknown): string => Buffer.from(JSON.stringify(value)).toString('base64url');
  const input = `${part(header)}.${part(claims)}`;
  const signature = sign('sha256', Buffer.from(input), { key, dsaEncoding: 'ieee-p1363' });
  return `${input}.${signature.toString('base64url')}`;
}

describe('the session against the HTTP double', () => {
  const world: AgentDouble = useAgentDouble();
  let session: Session;
  let api: FakeApi;
  let key: KeyObject;

  beforeEach(() => {
    api = world.api;
    key = privateKeyOf(world.key);
    session = createSession({
      client: createAgentClient(api.url, api.fetch),
      identityId,
      key,
      clock: world.clock,
    });
  });

  it('signs in by exchanging a key-signed assertion for a token', async () => {
    const reply = await session.signIn(new AbortController().signal);
    expect(reply.response?.status).toBe(200);
    expect(isRecord(reply.data) && typeof reply.data['token'] === 'string').toBe(true);
    expect(api.tokens()).toHaveLength(1);
    expect(api.violations).toEqual([]);
  });

  it('signs in twice with two distinct one-time assertions and tokens', async () => {
    const signal = new AbortController().signal;
    const first = await session.signIn(signal);
    const second = await session.signIn(signal);
    expect(first.response?.status).toBe(200);
    expect(second.response?.status).toBe(200);
    expect(api.tokens()).toHaveLength(2);
    const assertions = api.tokens().map((entry) => {
      if (!isRecord(entry.body) || typeof entry.body['assertion'] !== 'string') {
        throw new Error('a token request carried no assertion');
      }
      return entry.body['assertion'];
    });
    expect(assertions[0]).not.toBe(assertions[1]);
  });

  it('has the double refuse a reused jti while a fresh assertion passes', async () => {
    const issuedAt = Math.floor(world.clock.wall() / 1000);
    const jti = randomUUID();
    const fresh = signAssertion({ key, identityId, issuedAt, jti });
    const good = await api.probe('POST', assertionPath, {
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ assertion: fresh }),
    });
    expect(good.status).toBe(200);
    expect(good.violations).toEqual([]);
    const replay = await api.probe('POST', assertionPath, {
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ assertion: fresh }),
    });
    expect(replay.status).toBe(401);
    expect(replay.body).toMatchObject({ error: { code: 'unauthenticated' } });
    const control = await api.probe('POST', assertionPath, {
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ assertion: signAssertion({ key, identityId, issuedAt }) }),
    });
    expect(control.status).toBe(200);
  });

  it('has the double refuse an assertion signed by another key while the enrolment key passes', async () => {
    const issuedAt = Math.floor(world.clock.wall() / 1000);
    const stranger: GeneratedKey = ecKey('P-256');
    const wrong = await api.probe('POST', assertionPath, {
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({
        assertion: signAssertion({
          key: createPrivateKey(stranger.pem),
          identityId,
          issuedAt,
        }),
      }),
    });
    expect(wrong.status).toBe(401);
    expect(wrong.body).toMatchObject({ error: { code: 'unauthenticated' } });
    const right = await api.probe('POST', assertionPath, {
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ assertion: signAssertion({ key, identityId, issuedAt }) }),
    });
    expect(right.status).toBe(200);
  });

  it('has the double refuse an unknown token-request field and accept the bare request', async () => {
    const issuedAt = Math.floor(world.clock.wall() / 1000);
    const assertion = signAssertion({ key, identityId, issuedAt });
    const extra = await api.probe('POST', assertionPath, {
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ assertion, surprise: true }),
    });
    expect(extra.status).toBe(401);
    expect(extra.violations.join('\n')).toContain('additionalProperties');
    const control = await api.probe('POST', assertionPath, {
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ assertion }),
    });
    expect(control.status).toBe(200);
    expect(control.violations).toEqual([]);
  });

  it('has the double refuse an extra assertion claim or a key in its header', async () => {
    const nowSeconds = Math.floor(world.clock.wall() / 1000);
    const claims = {
      iss: identityId,
      sub: identityId,
      aud: audience,
      jti: randomUUID(),
      iat: nowSeconds,
      exp: nowSeconds + 60,
    };
    const header = { alg: 'ES256', typ: 'JWT' };
    const send = (token: string): Promise<{ status: number }> =>
      api.probe('POST', assertionPath, {
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ assertion: token }),
      });
    const extraClaim = await send(ownAssertion(header, { ...claims, extra: true }, key));
    expect(extraClaim.status).toBe(401);
    const embeddedKey = await send(
      ownAssertion({ ...header, jwk: world.key.publicKey.export({ format: 'jwk' }) }, claims, key),
    );
    expect(embeddedKey.status).toBe(401);
    const control = await send(ownAssertion(header, { ...claims, jti: randomUUID() }, key));
    expect(control.status).toBe(200);
  });

  it('renews the token before a call once it is ten minutes old and not before', async () => {
    const signal = new AbortController().signal;
    await session.signIn(signal);
    const seen: string[] = [];
    const operation = (headers: { Authorization: string }): Promise<Reply> => {
      seen.push(headers.Authorization);
      return Promise.resolve({ data: null });
    };
    world.clock.jump(renewAfterMs - 1);
    await session.call(operation, signal);
    expect(api.tokens()).toHaveLength(1);
    world.clock.jump(renewAfterMs);
    await session.call(operation, signal);
    expect(api.tokens()).toHaveLength(2);
    expect(seen).toHaveLength(2);
    expect(seen[0]).not.toBe(seen[1]);
    expect(api.tokens()).toHaveLength(2);
  });

  it('gives up a renewal that hangs and calls with the token it still has', async () => {
    const signal = new AbortController().signal;
    await session.signIn(signal);
    api.scriptToken({ kind: 'hang' });
    const seen: string[] = [];
    world.clock.jump(renewAfterMs);

    await session.call(
      (headers) => {
        seen.push(headers.Authorization);
        return Promise.resolve({ data: null });
      },
      signal,
      // Half of an odd limit, as the heartbeat passes it.
      50.5,
    );

    expect(seen).toEqual([`Bearer ${api.issuedTokens()[0] ?? ''}`]);
  });

  it('renews once after a 401 and retries with the same Idempotency-Key', async () => {
    const signal = new AbortController().signal;
    await session.signIn(signal);
    api.scriptClaim({ kind: 'error', status: 401, code: 'token_expired' });
    const client = createAgentClient(api.url, api.fetch);
    const idempotencyKey = randomUUID();
    const reply = await session.call(
      (headers) =>
        claimJob({
          client,
          headers: { ...headers, 'Idempotency-Key': idempotencyKey },
          signal,
        }),
      signal,
    );
    expect(reply.response?.status).toBe(200);
    expect(reply.data).toEqual({ job: null });
    expect(api.tokens()).toHaveLength(2);
    const claims = api.claims();
    expect(claims).toHaveLength(2);
    expect(claims[0]?.idempotencyKey).toBe(idempotencyKey);
    expect(claims[1]?.idempotencyKey).toBe(idempotencyKey);
    expect(claims[0]?.authorization).not.toBe(claims[1]?.authorization);
  });

  it('stops with a refused identity when a second attempt is also answered 401', async () => {
    const signal = new AbortController().signal;
    await session.signIn(signal);
    api.scriptClaim({ kind: 'error', status: 401, code: 'token_expired' });
    api.scriptClaim({ kind: 'error', status: 401, code: 'token_expired' });
    const client = createAgentClient(api.url, api.fetch);
    const call = session.call(
      (headers) =>
        claimJob({
          client,
          headers: { ...headers, 'Idempotency-Key': randomUUID() },
          signal,
        }),
      signal,
    );
    await expect(call).rejects.toBeInstanceOf(CliError);
    await expect(call).rejects.toMatchObject({ code: 'sign_in_refused' });
    expect(api.claims()).toHaveLength(2);
    expect(api.tokens()).toHaveLength(2);
  });

  it('stops without retrying when the double revoked the identity after sign-in', async () => {
    const signal = new AbortController().signal;
    await session.signIn(signal);
    api.revokeIdentity();
    const client = createAgentClient(api.url, api.fetch);
    const call = session.call(
      (headers) =>
        claimJob({
          client,
          headers: { ...headers, 'Idempotency-Key': randomUUID() },
          signal,
        }),
      signal,
    );
    await expect(call).rejects.toBeInstanceOf(CliError);
    await expect(call).rejects.toMatchObject({ code: 'identity_revoked' });
    expect(api.claims()).toHaveLength(1);
    expect(api.tokens()).toHaveLength(1);
  });

  it('stops without retrying when the server reports the identity revoked', async () => {
    const signal = new AbortController().signal;
    await session.signIn(signal);
    api.scriptClaim({ kind: 'error', status: 401, code: 'identity_revoked' });
    const client = createAgentClient(api.url, api.fetch);
    const call = session.call(
      (headers) =>
        claimJob({
          client,
          headers: { ...headers, 'Idempotency-Key': randomUUID() },
          signal,
        }),
      signal,
    );
    await expect(call).rejects.toBeInstanceOf(CliError);
    await expect(call).rejects.toMatchObject({ code: 'identity_revoked' });
    expect(api.claims()).toHaveLength(1);
    expect(api.tokens()).toHaveLength(1);
  });
});
