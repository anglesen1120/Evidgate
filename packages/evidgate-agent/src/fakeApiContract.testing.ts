// The OpenAPI and JobSpec schemas the test double holds every request and every answer to: request
// bodies compile with Ajv 2020 (unknown fields refused), answers go through the CLI response validator.
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import {
  createContractAjv,
  createOpenApiResponseValidator,
  type ContractValidationError,
} from '@evidgate/cli';
import type { ValidateFunction } from 'ajv/dist/2020.js';
import { parse } from 'yaml';

type Json = Record<string, unknown>;

const repositoryRoot = join(dirname(fileURLToPath(import.meta.url)), '../../..');
const componentsId = 'urn:evidgate:agent-double:components';

/** The agent's three routes, by the operationId `contracts/openapi.yaml` gives them. */
export const agentOperations = {
  token: 'exchangeAgentToken',
  claim: 'claimJob',
  heartbeat: 'heartbeatJob',
} as const;

export type AgentOperation = keyof typeof agentOperations;

export type RequestSchemaName = 'AgentTokenRequest' | 'JobHeartbeatRequest';

export interface ContractCheck {
  /** Why the body is not the component schema named; empty when it is. */
  requestErrors(name: RequestSchemaName, value: unknown): readonly string[];
  /** Why the answer body breaks the declared response; empty when it does not. */
  responseErrors(operationId: string, status: number, body: unknown): readonly string[];
}

let shared: ContractCheck | undefined;

export function agentContract(): ContractCheck {
  shared ??= compileContract();
  return shared;
}

function compileContract(): ContractCheck {
  const document = loadedDocument();
  const responses = createOpenApiResponseValidator(document);
  for (const id of Object.values(agentOperations)) {
    if (responses.operation(id) === undefined) {
      throw new Error(`contracts/openapi.yaml declares no operation '${id}'`);
    }
  }
  const requests = requestValidators(document);
  return {
    requestErrors: (name, value) => failedChecks(requests(name), value),
    responseErrors: (operationId, status, body) =>
      responses.validateResponse(operationId, status, body).errors.map(explain),
  };
}

function explain(error: ContractValidationError): string {
  return `${error.path === '' ? '/' : error.path} ${error.reason}`;
}

function loadedDocument(): Json {
  const text = readFileSync(join(repositoryRoot, 'contracts/openapi.yaml'), 'utf8');
  const parsed: unknown = parse(text);
  const document = recordOf(parsed, 'contracts/openapi.yaml');
  inlineJobSpec(document);
  withHeartbeatReason(document);
  return document;
}

/** The end reason a `finished` heartbeat may carry, until this tree's contract lists it. */
function withHeartbeatReason(document: Json): void {
  const components = recordOf(document['components'], 'components');
  const schemas = recordOf(components['schemas'], 'components.schemas');
  const heartbeat = recordOf(schemas['JobHeartbeatRequest'], 'JobHeartbeatRequest');
  const properties = recordOf(heartbeat['properties'], 'JobHeartbeatRequest.properties');
  properties['reason'] ??= {
    type: 'string',
    enum: [
      'completed',
      'tests_failed',
      'jobspec_invalid',
      'secret_unavailable',
      'setup_failed',
      'limit_reached',
      'artifact_policy',
      'runner_error',
    ],
  };
}

/** `ClaimedJobDto.job_spec` refers to the JobSpec file the response validator cannot load. */
function inlineJobSpec(document: Json): void {
  const components = recordOf(document['components'], 'components');
  const schemas = recordOf(components['schemas'], 'components.schemas');
  const text = readFileSync(join(repositoryRoot, 'contracts/schemas/jobspec.v1.json'), 'utf8');
  const parsed: unknown = JSON.parse(text);
  const spec: Json = { ...recordOf(parsed, 'contracts/schemas/jobspec.v1.json') };
  const definitions = recordOf(spec['$defs'], 'jobspec.v1.json $defs');
  delete spec['$defs'];
  delete spec['$id'];
  delete spec['$schema'];
  for (const [name, definition] of Object.entries(definitions)) {
    if (name in schemas) {
      throw new Error(`component '${name}' collides with a JobSpec definition`);
    }
    schemas[name] = definition;
  }
  schemas['JobSpecV1'] = spec;
  const claimed = recordOf(schemas['ClaimedJobDto'], 'ClaimedJobDto');
  const properties = recordOf(claimed['properties'], 'ClaimedJobDto.properties');
  properties['job_spec'] = { $ref: '#/components/schemas/JobSpecV1' };
}

function requestValidators(document: Json): (name: RequestSchemaName) => ValidateFunction {
  const ajv = createContractAjv();
  ajv.addSchema({ $id: componentsId, components: document['components'] });
  const schemas = recordOf(recordOf(document['components'], 'components')['schemas'], 'schemas');
  const compiled = new Map<RequestSchemaName, ValidateFunction>();
  return (name) => {
    const known = compiled.get(name);
    if (known !== undefined) {
      return known;
    }
    const schema = recordOf(schemas[name], `components.schemas.${name}`);
    // The bodies the agent sends are closed: a member the schema does not name is refused.
    const body = recordOf(
      absoluteRefs({ ...schema, additionalProperties: false }),
      `schema ${name}`,
    );
    const validate = ajv.compile(body);
    compiled.set(name, validate);
    return validate;
  };
}

function absoluteRefs(node: unknown): unknown {
  if (Array.isArray(node)) {
    return node.map((entry) => absoluteRefs(entry));
  }
  if (typeof node !== 'object' || node === null) {
    return node;
  }
  const result: Record<string, unknown> = {};
  for (const [key, value] of Object.entries(node)) {
    if (key === '$ref' && typeof value === 'string' && value.startsWith('#/components/schemas/')) {
      result[key] = `${componentsId}${value}`;
    } else {
      result[key] = absoluteRefs(value);
    }
  }
  return result;
}

function failedChecks(validate: ValidateFunction, value: unknown): readonly string[] {
  if (validate(value)) {
    return [];
  }
  return (validate.errors ?? []).map(
    (error) => `${error.instancePath === '' ? '/' : error.instancePath} ${error.keyword}`,
  );
}

function recordOf(value: unknown, where: string): Json {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) {
    throw new Error(`${where} is not a mapping`);
  }
  return value as Json;
}
