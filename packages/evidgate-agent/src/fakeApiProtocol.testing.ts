// The protocol rules the test double enforces and the parts of its answers it builds: ES256
// assertion verification, heartbeat bodies, error envelopes, dates and request ids.
import { randomUUID, verify, type KeyObject } from 'node:crypto';
import type { IncomingMessage } from 'node:http';

import { isRecord } from './claim.js';

export const assertionAudience = 'urn:evidgate:agents:token';
export const bearerPattern = /^Bearer \S+$/;

const jtiPattern = /^[\x21-\x7e]{1,128}$/;
const clockSkewSeconds = 30;
const assertionLifeSeconds = 60;
const claimNames = ['iss', 'sub', 'aud', 'jti', 'iat', 'exp'];

export type AssertionVerdict = { readonly ok: false } | { readonly ok: true; readonly jti: string };

export interface AssertionExpectations {
  readonly identityId: string;
  readonly publicKey: KeyObject;
  readonly nowSeconds: number;
}

/**
 * The verdict of one ES256 assertion: only `alg: ES256` with `typ: JWT` and no other header member,
 * exactly the six claims, `iss` and `sub` the identity, the fixed audience, a fresh `jti` shape, a
 * lifetime of at most 60 s inside the 30 s skew, and a signature by the enrolment key.
 */
export function checkAssertion(
  assertion: string,
  expectations: AssertionExpectations,
): AssertionVerdict {
  const parts = assertion.split('.');
  const headerPart = parts[0];
  const payloadPart = parts[1];
  const signaturePart = parts[2];
  if (
    parts.length !== 3 ||
    headerPart === undefined ||
    payloadPart === undefined ||
    signaturePart === undefined
  ) {
    return { ok: false };
  }
  if (!acceptedHeader(headerPart)) {
    return { ok: false };
  }
  const jti = acceptedClaims(decodedJson(payloadPart), expectations);
  if (jti === undefined) {
    return { ok: false };
  }
  return signed(expectations.publicKey, headerPart, payloadPart, signaturePart)
    ? { ok: true, jti }
    : { ok: false };
}

function acceptedHeader(part: string): boolean {
  const header = decodedJson(part);
  if (!isRecord(header) || header['alg'] !== 'ES256' || header['typ'] !== 'JWT') {
    return false;
  }
  return Object.keys(header).every((name) => name === 'alg' || name === 'typ');
}

/** The `jti` of an accepted payload, or undefined when a claim is missing, wrong or expired. */
function acceptedClaims(payload: unknown, expectations: AssertionExpectations): string | undefined {
  if (!isRecord(payload)) {
    return undefined;
  }
  if (
    Object.keys(payload).length !== claimNames.length ||
    claimNames.some((name) => !(name in payload))
  ) {
    return undefined;
  }
  const { iss, sub, aud, jti, iat, exp } = payload;
  if (iss !== expectations.identityId || sub !== expectations.identityId) {
    return undefined;
  }
  if (aud !== assertionAudience || typeof jti !== 'string' || !jtiPattern.test(jti)) {
    return undefined;
  }
  if (typeof iat !== 'number' || typeof exp !== 'number') {
    return undefined;
  }
  if (!Number.isSafeInteger(iat) || !Number.isSafeInteger(exp)) {
    return undefined;
  }
  if (exp - iat > assertionLifeSeconds || exp <= iat) {
    return undefined;
  }
  if (
    iat > expectations.nowSeconds + clockSkewSeconds ||
    exp <= expectations.nowSeconds - clockSkewSeconds
  ) {
    return undefined;
  }
  return jti;
}

function signed(
  publicKey: KeyObject,
  headerPart: string,
  payloadPart: string,
  signaturePart: string,
): boolean {
  try {
    const signature = Buffer.from(signaturePart, 'base64url');
    const signedBytes = Buffer.from(`${headerPart}.${payloadPart}`);
    return verify('sha256', signedBytes, { key: publicKey, dsaEncoding: 'ieee-p1363' }, signature);
  } catch {
    return false;
  }
}

function decodedJson(part: string): unknown {
  try {
    const text = Buffer.from(part, 'base64url').toString('utf8');
    const parsed: unknown = JSON.parse(text);
    return parsed;
  } catch {
    return undefined;
  }
}

export interface Heartbeat {
  readonly leaseId: string;
  readonly epoch: number;
  readonly status: 'running' | 'finished' | undefined;
}

/** A heartbeat body that already passed the contract check, read into typed members. */
export function heartbeatOf(body: unknown): Heartbeat {
  if (
    !isRecord(body) ||
    typeof body['lease_id'] !== 'string' ||
    typeof body['epoch'] !== 'number'
  ) {
    throw new Error('a heartbeat body passed validation but cannot be read');
  }
  const status = body['status'];
  return {
    leaseId: body['lease_id'],
    epoch: body['epoch'],
    status: status === 'running' || status === 'finished' ? status : undefined,
  };
}

export function assertionOf(body: unknown): string | undefined {
  return isRecord(body) && typeof body['assertion'] === 'string' ? body['assertion'] : undefined;
}

export function errorEnvelope(
  code: string,
  message: string,
  retryable: boolean,
  id: string = requestId(),
): unknown {
  return { error: { code, message, request_id: id, retryable } };
}

export function httpDate(now: number): string {
  return new Date(Math.floor(now / 1000) * 1000).toUTCString();
}

export function requestId(): string {
  return `req_${randomUUID()}`;
}

export function jsonBody(
  text: string,
): { readonly ok: true; readonly value: unknown } | { readonly ok: false } {
  if (text === '') {
    return { ok: true, value: undefined };
  }
  try {
    const value: unknown = JSON.parse(text);
    return { ok: true, value };
  } catch {
    return { ok: false };
  }
}

export function headerOf(request: IncomingMessage, name: string): string | undefined {
  const value = request.headers[name];
  return Array.isArray(value) ? value.join(', ') : value;
}

export function readBody(request: IncomingMessage): Promise<Buffer> {
  return new Promise((resolve, reject) => {
    const chunks: Buffer[] = [];
    request.on('data', (chunk: Buffer) => {
      chunks.push(chunk);
    });
    request.on('end', () => {
      resolve(Buffer.concat(chunks));
    });
    request.on('error', reject);
  });
}
