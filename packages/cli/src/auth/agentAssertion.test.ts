// An agent written for Node can produce the exchange assertion: ES256 over header.claims with the raw r||s signature
// form, from a PKCS#8 P-256 key as the enrolment bundle carries it. The .NET verifier reads the same committed vector.
import { createPrivateKey, createPublicKey, generateKeyPairSync, sign, verify } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

interface Vector {
  identity_id: string;
  issued_at: number;
  public_key: string;
  assertion: string;
}

const vector = JSON.parse(
  readFileSync(
    join(
      dirname(fileURLToPath(import.meta.url)),
      '../../../../tests/Identity.IntegrationTests/Agents/agent-assertion.node.json',
    ),
    'utf8',
  ),
) as Vector;

function signAssertion(privateKeyPem: string, identityId: string, issuedAt: number): string {
  const claims = {
    iss: identityId,
    sub: identityId,
    aud: 'urn:evidgate:agents:token',
    jti: '018f0000-0000-7000-8000-0000000000f2',
    iat: issuedAt,
    exp: issuedAt + 60,
  };
  const input = [{ alg: 'ES256', typ: 'JWT' }, claims]
    .map((part) => Buffer.from(JSON.stringify(part)).toString('base64url'))
    .join('.');
  const signature = sign('sha256', Buffer.from(input), {
    key: createPrivateKey(privateKeyPem),
    dsaEncoding: 'ieee-p1363',
  });

  return `${input}.${signature.toString('base64url')}`;
}

function verifies(assertion: string, publicKeyDer: Buffer): boolean {
  const [header = '', claims = '', signature = ''] = assertion.split('.');

  return verify(
    'sha256',
    Buffer.from(`${header}.${claims}`),
    {
      key: createPublicKey({ key: publicKeyDer, format: 'der', type: 'spki' }),
      dsaEncoding: 'ieee-p1363',
    },
    Buffer.from(signature, 'base64url'),
  );
}

describe('agent exchange assertion signed with node crypto', () => {
  it('signs a 64-byte ES256 signature from a PKCS#8 P-256 key', () => {
    const pair = generateKeyPairSync('ec', {
      namedCurve: 'P-256',
      privateKeyEncoding: { type: 'pkcs8', format: 'pem' },
      publicKeyEncoding: { type: 'spki', format: 'der' },
    });

    const assertion = signAssertion(pair.privateKey, vector.identity_id, vector.issued_at);

    expect(Buffer.from(assertion.split('.')[2] ?? '', 'base64url')).toHaveLength(64);
    expect(verifies(assertion, pair.publicKey)).toBe(true);
  });

  it('keeps the committed vector in the form the server test verifies', () => {
    const publicKey = Buffer.from(vector.public_key, 'base64');

    expect(publicKey).toHaveLength(91);
    expect(verifies(vector.assertion, publicKey)).toBe(true);
  });
});
