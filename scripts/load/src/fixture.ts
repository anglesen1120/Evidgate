// The fixture file: which synthetic tenants exist and where each token comes from.
import { registerSecret } from '@evidgate/cli/shared';

import { Refusal } from './errors.js';
import type { Runtime } from './runtime.js';

export interface Tenant {
  readonly name: string;
  readonly role: 'burst' | 'quota';
  readonly producers: number;
  readonly projectId: string;
  readonly suiteRevisionId: string;
  readonly caseRevisionId: string;
  readonly caseId: string;
  readonly environmentRevisionId: string;
  readonly targetEnv: string;
  readonly tokenEnv: string;
}

/** A tenant with the ingest token its environment variable holds. */
export interface Credential {
  readonly tenant: Tenant;
  readonly ingestToken: string;
}

const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const targetEnvPattern = /^[a-z0-9][a-z0-9_-]{0,63}$/;
const tokenEnvPattern = /^[A-Z][A-Z0-9_]*$/;
/** The manifest allows 256 shards, one per producer. */
const maxProducers = 256;

export async function loadFixture(runtime: Runtime, path: string): Promise<Tenant[]> {
  let document: unknown;
  try {
    document = JSON.parse(await runtime.readFile(path));
  } catch {
    throw new Refusal('--fixture could not be read as JSON');
  }
  const tenants = isRecord(document) ? document['tenants'] : undefined;
  if (!Array.isArray(tenants) || tenants.length === 0) {
    throw new Refusal('the fixture needs a non-empty "tenants" array');
  }
  return tenants.map((entry: unknown, index) => readTenant(entry, index));
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function readTenant(entry: unknown, index: number): Tenant {
  if (!isRecord(entry)) {
    throw new Refusal(`fixture tenant ${index} is not an object`);
  }
  const at = `fixture tenant ${index}`;
  const role = entry['role'];
  const producers = entry['producers'];
  if (entry['synthetic'] !== true) {
    throw new Refusal(`${at} is not marked "synthetic": true`);
  }
  if (role !== 'burst' && role !== 'quota') {
    throw new Refusal(`${at} has a role other than "burst" or "quota"`);
  }
  if (
    typeof producers !== 'number' ||
    !Number.isInteger(producers) ||
    producers < 1 ||
    producers > maxProducers
  ) {
    throw new Refusal(`${at} needs "producers" between 1 and ${maxProducers}`);
  }
  const text = (name: string, pattern: RegExp): string => {
    const value = entry[name];
    if (typeof value !== 'string' || !pattern.test(value)) {
      throw new Refusal(`${at} has a missing or malformed "${name}"`);
    }
    return value;
  };
  return {
    name: text('name', /\S/),
    role,
    producers,
    projectId: text('projectId', uuidPattern),
    suiteRevisionId: text('suiteRevisionId', uuidPattern),
    caseRevisionId: text('caseRevisionId', uuidPattern),
    caseId: text('caseId', uuidPattern),
    environmentRevisionId: text('environmentRevisionId', uuidPattern),
    targetEnv: text('targetEnv', targetEnvPattern),
    tokenEnv: text('tokenEnv', tokenEnvPattern),
  };
}

/** Reads and registers each tenant's token, all of them before anything is sent. */
export function credentialsFor(runtime: Runtime, tenants: readonly Tenant[]): Credential[] {
  return tenants.map((tenant) => {
    const ingestToken = runtime.env[tenant.tokenEnv];
    if (ingestToken === undefined || ingestToken === '') {
      throw new Refusal(`${tenant.tokenEnv} is not set (ingest token of tenant ${tenant.name})`);
    }
    registerSecret(ingestToken);
    return { tenant, ingestToken };
  });
}
