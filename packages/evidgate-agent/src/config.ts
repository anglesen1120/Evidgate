// `evidgate-agent.yaml`: where the API is, which identity this agent is, and where its key and secrets
// live. Unknown keys are refused, and the file holds no secret value.
import { dirname, resolve } from 'node:path';

import { checkApiUrl, CliError, readFileBounded } from '@evidgate/cli/shared';
import { parseDocument } from 'yaml';

import { boundedInteger, parseSandbox } from './sandbox/config.js';
import type { SandboxConfig } from './sandbox/types.js';

/** Where the agent finds one secret: an environment variable or a file of its own host. */
export type SecretSource = { readonly env: string } | { readonly file: string };

export interface AgentConfig {
  readonly apiUrl: string;
  readonly identityId: string;
  readonly keyFile: string;
  /** By secret name, the part after `secret:` in a job's reference. */
  readonly secrets: ReadonlyMap<string, SecretSource>;
  /** Present when the file configures how jobs run in containers. */
  readonly sandbox?: SandboxConfig;
  /** How long a running job may take to end after the first stop signal. */
  readonly stopTimeoutS: number;
  /** How long the files, events and finalize of one job may take once its containers are gone. */
  readonly deliveryTimeoutS: number;
}

export const timeoutBounds = Object.freeze({
  stopTimeoutS: { min: 1, max: 86_400, fallback: 600 },
  deliveryTimeoutS: { min: 1, max: 86_400, fallback: 600 },
});

const maxConfigBytes = 64 * 1024;
const identityPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const secretNamePattern = /^[A-Za-z0-9_.-]{1,64}$/;
const envNamePattern = /^[A-Za-z_][A-Za-z0-9_]{0,127}$/;

export async function loadConfig(path: string): Promise<AgentConfig> {
  const read = await readFileBounded(path, maxConfigBytes);
  if (!read.ok) {
    const detail = read.failure.kind === 'unreadable' ? ` (${read.failure.errno})` : '';
    throw invalid(`cannot read ${path}: ${read.failure.kind}${detail}`);
  }
  return parseConfig(Buffer.from(read.bytes).toString('utf8'), dirname(resolve(path)));
}

/** Relative paths in the file are relative to `baseDirectory`, the file's own directory. */
export function parseConfig(text: string, baseDirectory: string): AgentConfig {
  const root = members(parseYaml(text), 'the file', [
    'api_url',
    'identity_id',
    'key_file',
    'secrets',
    'sandbox',
    'engines',
    'repositories',
    'registry',
    'egress',
    'stop_timeout_s',
    'delivery_timeout_s',
  ]);
  const api = checkApiUrl(required(root, 'api_url'));
  if ('problem' in api) {
    throw invalid(`api_url ${api.problem}`);
  }
  const identityId = required(root, 'identity_id');
  if (!identityPattern.test(identityId)) {
    throw invalid('identity_id must be the lower-case UUID of the service identity');
  }
  const secrets = secretSources(root.get('secrets'), baseDirectory);
  const sandbox = parseSandbox(root, new Set(secrets.keys()), baseDirectory);
  return Object.freeze({
    apiUrl: api.url,
    identityId,
    keyFile: resolve(baseDirectory, required(root, 'key_file')),
    secrets,
    ...(sandbox === undefined ? {} : { sandbox }),
    stopTimeoutS: boundedInteger(
      root.get('stop_timeout_s'),
      'stop_timeout_s',
      timeoutBounds.stopTimeoutS,
    ),
    deliveryTimeoutS: boundedInteger(
      root.get('delivery_timeout_s'),
      'delivery_timeout_s',
      timeoutBounds.deliveryTimeoutS,
    ),
  });
}

function parseYaml(text: string): unknown {
  // `parse` would print a warning that quotes the file, which may hold something pasted by
  // mistake; a document is read instead and a warning refuses it like an error.
  const document = parseDocument(text);
  const problem = document.errors[0] ?? document.warnings[0];
  if (problem !== undefined) {
    throw invalid(`the file is not valid YAML at line ${problem.linePos?.[0].line ?? '?'}`);
  }
  try {
    // Maps, so no key can reach an object's prototype; no aliases, so no document expands.
    return document.toJS({ mapAsMap: true, maxAliasCount: 0 }) as unknown;
  } catch {
    throw invalid('the file is not valid YAML');
  }
}

function secretSources(value: unknown, baseDirectory: string): ReadonlyMap<string, SecretSource> {
  const sources = new Map<string, SecretSource>();
  if (value === undefined || value === null) {
    return sources;
  }
  if (!(value instanceof Map)) {
    throw invalid('secrets must be a mapping');
  }
  for (const [name, entry] of value as ReadonlyMap<unknown, unknown>) {
    if (typeof name !== 'string' || !secretNamePattern.test(name)) {
      throw invalid('a secret name must be 1-64 letters, digits, "_", "." or "-"');
    }
    const source = members(entry, `secrets.${name}`, ['env', 'file']);
    if (source.size !== 1) {
      throw invalid(`secrets.${name} needs exactly one of env and file`);
    }
    if (source.has('env')) {
      const env = required(source, 'env');
      if (!envNamePattern.test(env)) {
        throw invalid(`secrets.${name}.env is not a variable name`);
      }
      sources.set(name, { env });
    } else {
      sources.set(name, { file: resolve(baseDirectory, required(source, 'file')) });
    }
  }
  return sources;
}

export function members(
  value: unknown,
  where: string,
  known: readonly string[],
): Map<string, unknown> {
  if (!(value instanceof Map)) {
    throw invalid(`${where} must be a mapping`);
  }
  const result = new Map<string, unknown>();
  for (const [key, member] of value as ReadonlyMap<unknown, unknown>) {
    if (typeof key !== 'string' || !known.includes(key)) {
      throw invalid(`${where} has an unknown key; the keys are ${known.join(', ')}`);
    }
    result.set(key, member);
  }
  return result;
}

export function required(values: ReadonlyMap<string, unknown>, key: string): string {
  const value = values.get(key);
  if (typeof value !== 'string' || value.length === 0) {
    throw invalid(`${key} must be a non-empty string`);
  }
  return value;
}

export function invalid(problem: string): CliError {
  return new CliError(problem, { code: 'invalid_config' });
}
