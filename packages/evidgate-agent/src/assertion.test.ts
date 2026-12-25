// The proof of possession the agent sends to exchange for a token: its shape is the one the server
// verifies, and the key file it reads is refused by the name of its problem.
import { createPublicKey, verify, type KeyObject } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import { describe, expect, it } from 'vitest';

import { encryptedKey, ecKey, keyBody, publicPemOf, rsaKey } from './agentKeys.testing.js';
import { loadEnrolmentKey, signAssertion } from './assertion.js';
import { createLogSink } from './logSink.testing.js';
import { useScratchDirectory } from './scratchDirectory.testing.js';

interface Vector {
  identity_id: string;
  issued_at: number;
  public_key: string;
  assertion: string;
}

// The vector the .NET verifier also reads; its signing key was discarded.
const vector = JSON.parse(
  readFileSync(
    join(
      dirname(fileURLToPath(import.meta.url)),
      '../../../tests/Identity.IntegrationTests/Agents/agent-assertion.node.json',
    ),
    'utf8',
  ),
) as Vector;

function segments(assertion: string): [header: string, claims: string, signature: string] {
  const [header = '', claims = '', signature = ''] = assertion.split('.');
  return [header, claims, signature];
}

function decoded(segment: string): Record<string, unknown> {
  return JSON.parse(Buffer.from(segment, 'base64url').toString('utf8')) as Record<string, unknown>;
}

function expectNoKeyBytes(message: string, pem: string): void {
  const body = keyBody(pem);
  expect(body.length).toBeGreaterThan(32);
  expect(message).not.toContain(body);
  for (let offset = 0; offset + 16 <= body.length; offset += 16) {
    expect(message).not.toContain(body.slice(offset, offset + 16));
  }
}

function verifiesEs256(assertion: string, publicKey: KeyObject): boolean {
  const [header, claims, signature] = segments(assertion);
  return verify(
    'sha256',
    Buffer.from(`${header}.${claims}`),
    { key: publicKey, dsaEncoding: 'ieee-p1363' },
    Buffer.from(signature, 'base64url'),
  );
}

const scratch = useScratchDirectory();
const vectorKey = createPublicKey({
  key: Buffer.from(vector.public_key, 'base64'),
  format: 'der',
  type: 'spki',
});

async function loadPem(pem: string): Promise<KeyObject> {
  const path = await scratch.write('key.pem', pem);
  return loadEnrolmentKey(path, createLogSink().log);
}

describe('signAssertion', () => {
  it('writes the header and claims of the committed vector byte for byte', async () => {
    const [vectorHeader, vectorClaims] = segments(vector.assertion);
    const claims = decoded(vectorClaims);
    const key = await loadPem(ecKey('P-256').pem);

    const assertion = signAssertion({
      key,
      identityId: vector.identity_id,
      issuedAt: vector.issued_at,
      jti: String(claims['jti']),
    });

    const [header, signedClaims] = segments(assertion);
    expect(header).toBe(vectorHeader);
    expect(signedClaims).toBe(vectorClaims);
    expect(decoded(header)).toEqual({ alg: 'ES256', typ: 'JWT' });
    expect(claims).toEqual({
      iss: vector.identity_id,
      sub: vector.identity_id,
      aud: 'urn:evidgate:agents:token',
      jti: claims['jti'],
      iat: vector.issued_at,
      exp: vector.issued_at + 60,
    });
  });

  it('keeps the committed vector verifiable against its public key', () => {
    expect(Buffer.from(vector.public_key, 'base64')).toHaveLength(91);
    expect(verifiesEs256(vector.assertion, vectorKey)).toBe(true);
  });

  it('signs a 64-byte signature that its own public key verifies', async () => {
    const pair = ecKey('P-256');
    const key = await loadPem(pair.pem);
    const assertion = signAssertion({ key, identityId: vector.identity_id, issuedAt: 100 });

    expect(Buffer.from(segments(assertion)[2], 'base64url')).toHaveLength(64);
    expect(verifiesEs256(assertion, pair.publicKey)).toBe(true);
    const [header, claims] = segments(assertion);
    const otherClaims = Buffer.from(JSON.stringify({ ...decoded(claims), exp: 101 })).toString(
      'base64url',
    );
    expect(
      verifiesEs256(`${header}.${otherClaims}.${segments(assertion)[2]}`, pair.publicKey),
    ).toBe(false);
  });

  it('never repeats a jti over a thousand assertions', async () => {
    const key = await loadPem(ecKey('P-256').pem);
    const seen = new Set<string>();

    for (let index = 0; index < 1000; index += 1) {
      const assertion = signAssertion({ key, identityId: vector.identity_id, issuedAt: 1 });
      seen.add(String(decoded(segments(assertion)[1])['jti']));
    }

    expect(seen.size).toBe(1000);
  });
});

describe('loadEnrolmentKey', () => {
  async function refusalOf(content: string, mode = 0o600): Promise<Error & { code?: string }> {
    const path = await scratch.write('key.pem', content, mode);
    const reason = await loadEnrolmentKey(path, createLogSink().log).then(
      () => undefined,
      (error: unknown) => error,
    );
    if (!(reason instanceof Error)) {
      throw new Error('the key file was accepted');
    }
    return reason;
  }

  it('loads a P-256 PKCS#8 key and a SEC1 key', async () => {
    for (const encoding of ['pkcs8', 'sec1'] as const) {
      const key = ecKey('P-256', encoding);

      const loaded = await loadPem(key.pem);

      expect(loaded.asymmetricKeyType).toBe('ec');
      expect(loaded.asymmetricKeyDetails?.namedCurve).toBe('prime256v1');
    }
  });

  it('refuses a P-384 key by its curve, naming P-256 and no key bytes', async () => {
    const key = ecKey('P-384');

    const reason = await refusalOf(key.pem);

    expect(reason.code).toBe('invalid_key');
    expect(reason.message).toContain('secp384r1');
    expect(reason.message).toContain('P-256');
    expectNoKeyBytes(reason.message, key.pem);
  });

  it('refuses an RSA key by its type, with no key bytes', async () => {
    const key = rsaKey();

    const reason = await refusalOf(key.pem);

    expect(reason.message).toContain('holds a rsa key');
    expectNoKeyBytes(reason.message, key.pem);
  });

  it('refuses an encrypted key because the agent cannot ask for a passphrase', async () => {
    const key = encryptedKey('correct horse battery');

    const reason = await refusalOf(key.pem);

    expect(reason.message).toContain('encrypted');
    expect(reason.message).toContain('passphrase');
    expectNoKeyBytes(reason.message, key.pem);
    expect(reason.message).not.toContain('correct horse battery');
  });

  it('refuses a public key file as not the private key', async () => {
    const publicPem = publicPemOf(ecKey('P-256'));

    const reason = await refusalOf(publicPem);

    expect(reason.message).toContain('public key');
    expectNoKeyBytes(reason.message, publicPem);
  });

  it('refuses text that is no PEM at all by that name', async () => {
    const reason = await refusalOf('this is not a key but it is long enough');

    expect(reason.message).toContain('is not a PEM private key');
    expect(reason.message).not.toContain('long enough');
  });

  it('refuses a key file other users can read, naming its mode', async () => {
    const key = ecKey('P-256');

    const reason = await refusalOf(key.pem, 0o640);

    expect(reason.message).toContain('0640');
    expectNoKeyBytes(reason.message, key.pem);
  });
});
