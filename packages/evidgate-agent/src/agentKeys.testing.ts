// Enrolment keys generated when the spec runs; no key is ever committed.
import { createPublicKey, generateKeyPairSync, type KeyObject } from 'node:crypto';

export interface GeneratedKey {
  /** The private key as the PEM text a key file would hold. */
  readonly pem: string;
  readonly publicKey: KeyObject;
}

/** An ECDSA key on `curve`, as PKCS#8 or SEC1 PEM. */
export function ecKey(
  curve: 'P-256' | 'P-384',
  encoding: 'pkcs8' | 'sec1' = 'pkcs8',
): GeneratedKey {
  const made = generateKeyPairSync('ec', {
    namedCurve: curve,
    privateKeyEncoding: { type: encoding, format: 'pem' },
    publicKeyEncoding: { type: 'spki', format: 'pem' },
  });
  return { pem: made.privateKey, publicKey: publicKeyOf(made.publicKey) };
}

export function rsaKey(): GeneratedKey {
  const made = generateKeyPairSync('rsa', {
    modulusLength: 2048,
    privateKeyEncoding: { type: 'pkcs8', format: 'pem' },
    publicKeyEncoding: { type: 'spki', format: 'pem' },
  });
  return { pem: made.privateKey, publicKey: publicKeyOf(made.publicKey) };
}

/** A P-256 PKCS#8 key sealed with a passphrase. */
export function encryptedKey(passphrase: string): GeneratedKey {
  const made = generateKeyPairSync('ec', {
    namedCurve: 'P-256',
    privateKeyEncoding: { type: 'pkcs8', format: 'pem', cipher: 'aes-256-cbc', passphrase },
    publicKeyEncoding: { type: 'spki', format: 'pem' },
  });
  return { pem: made.privateKey, publicKey: publicKeyOf(made.publicKey) };
}

/** The public half of a P-256 pair, as the PEM text of its public key file. */
export function publicPemOf(key: GeneratedKey): string {
  return key.publicKey.export({ type: 'spki', format: 'pem' }).toString();
}

/** The key material of a PEM, for asserting that no message repeats it. */
export function keyBody(pem: string): string {
  return pem.replace(/-----[^-\n]*-----|\s/g, '');
}

function publicKeyOf(pem: string): KeyObject {
  return createPublicKey(pem);
}
