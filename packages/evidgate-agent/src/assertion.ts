// The proof of possession an agent exchanges for a token: an ES256 JWT signed with its enrolment key,
// for a fixed audience, usable once and alive for at most 60 seconds.
import { createPrivateKey, randomUUID, sign, type KeyObject } from 'node:crypto';

import { CliError } from '@evidgate/cli/shared';

import type { Log } from './log.js';
import { readPrivateFile } from './privateFile.js';
import { keepSecret } from './redaction.js';

const audience = 'urn:evidgate:agents:token';
const lifeSeconds = 60;
const maxKeyBytes = 16 * 1024;

export interface AssertionInput {
  readonly key: KeyObject;
  readonly identityId: string;
  /** Epoch seconds. */
  readonly issuedAt: number;
  /** A value the server accepts once; a fresh one by default. */
  readonly jti?: string;
}

export function signAssertion({
  key,
  identityId,
  issuedAt,
  jti = randomUUID(),
}: AssertionInput): string {
  const part = (value: unknown): string => Buffer.from(JSON.stringify(value)).toString('base64url');
  const claims = {
    iss: identityId,
    sub: identityId,
    aud: audience,
    jti,
    iat: issuedAt,
    exp: issuedAt + lifeSeconds,
  };
  const input = `${part({ alg: 'ES256', typ: 'JWT' })}.${part(claims)}`;
  const signature = sign('sha256', Buffer.from(input), { key, dsaEncoding: 'ieee-p1363' });
  return `${input}.${signature.toString('base64url')}`;
}

/** The enrolment key of `path`, refused by the name of its problem. */
export async function loadEnrolmentKey(path: string, log: Log): Promise<KeyObject> {
  const file = await readPrivateFile(path, maxKeyBytes, log);
  if (!file.ok) {
    throw invalidKey(file.problem);
  }
  keepSecret(file.text);
  keepSecret(file.text.replace(/-----[^-\n]*-----|\s/g, ''));
  if (/-----BEGIN ENCRYPTED |^Proc-Type: 4,ENCRYPTED/m.test(file.text)) {
    throw invalidKey(`${path} holds an encrypted key; the agent cannot ask for a passphrase`);
  }
  if (/-----BEGIN (RSA )?PUBLIC KEY-----|-----BEGIN CERTIFICATE-----/.test(file.text)) {
    throw invalidKey(`${path} holds a public key or certificate, not the private key`);
  }
  let key: KeyObject;
  try {
    key = createPrivateKey(file.text);
  } catch {
    throw invalidKey(`${path} is not a PEM private key`);
  }
  if (key.asymmetricKeyType !== 'ec' || key.asymmetricKeyDetails?.namedCurve !== 'prime256v1') {
    const found = key.asymmetricKeyDetails?.namedCurve ?? key.asymmetricKeyType ?? 'unknown';
    throw invalidKey(`${path} holds a ${found} key; the enrolment key is ECDSA P-256`);
  }
  return key;
}

function invalidKey(problem: string): CliError {
  return new CliError(problem, { code: 'invalid_key' });
}
