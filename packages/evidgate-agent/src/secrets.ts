// A job names its secrets as `secret:<name>`; the values come only from the agent's own configuration
// and are registered with the redactor before anything else sees them.
import { inspect } from 'node:util';

import { minDerivedFormLength, redacted } from '@evidgate/cli/shared';

import type { SecretSource } from './config.js';
import type { Log } from './log.js';
import { readPrivateFile } from './privateFile.js';
import { keepSecret } from './redaction.js';

/** A resolved secret. Only `reveal` gives the value; every other way of showing it is masked. */
export class SecretValue {
  readonly #value: string;

  constructor(value: string) {
    this.#value = value;
  }

  reveal(): string {
    return this.#value;
  }

  toString(): string {
    return redacted;
  }

  toJSON(): string {
    return redacted;
  }

  [inspect.custom](): string {
    return redacted;
  }
}

export type SecretProblem = 'not_configured' | 'env_unset' | 'file_refused' | 'too_short';

export type SecretResolution =
  | { readonly ok: true; readonly values: ReadonlyMap<string, SecretValue> }
  | {
      readonly ok: false;
      readonly ref: string;
      readonly problem: SecretProblem;
      /** For a refused file: its path and why, never its content. */
      readonly detail?: string;
    };

export interface SecretHost {
  readonly sources: ReadonlyMap<string, SecretSource>;
  /** Only the variables a source names are read. */
  readonly env: NodeJS.ProcessEnv;
  readonly log: Log;
}

const maxSecretBytes = 64 * 1024;
const referencePrefix = 'secret:';

/** Every reference, or the first one that cannot be had. */
export async function resolveSecrets(
  refs: readonly string[],
  host: SecretHost,
): Promise<SecretResolution> {
  const values = new Map<string, SecretValue>();
  for (const ref of refs) {
    const source = ref.startsWith(referencePrefix)
      ? host.sources.get(ref.slice(referencePrefix.length))
      : undefined;
    if (source === undefined) {
      return { ok: false, ref, problem: 'not_configured' };
    }
    const read = await readValue(source, host);
    if ('problem' in read) {
      return { ok: false, ref, ...read };
    }
    // The redactor cannot safely mask the encoded forms of a shorter value.
    if (read.value.trim().length < minDerivedFormLength) {
      return { ok: false, ref, problem: 'too_short' };
    }
    keepSecret(read.value);
    values.set(ref, new SecretValue(read.value));
  }
  return { ok: true, values };
}

/**
 * Registers every configured secret with the redactor before any job runs, so a server that
 * echoes one is masked also while no job has named it.
 */
export async function maskSecrets(host: SecretHost): Promise<void> {
  for (const name of host.sources.keys()) {
    await resolveSecrets([`${referencePrefix}${name}`], host);
  }
}

async function readValue(
  source: SecretSource,
  host: SecretHost,
): Promise<{ value: string } | { problem: SecretProblem; detail?: string }> {
  if ('env' in source) {
    const value = host.env[source.env];
    return value === undefined || value === '' ? { problem: 'env_unset' } : { value };
  }
  const file = await readPrivateFile(source.file, maxSecretBytes, host.log);
  // Editors end a file with a newline that is no part of the secret.
  return file.ok
    ? { value: file.text.replace(/\r?\n$/, '') }
    : { problem: 'file_refused', detail: file.problem };
}
