// The HTTP handler of the test double: it checks every request against the contract, authenticates
// the agent, keeps leases, and validates every answer before it is written.
import { randomBytes, randomUUID } from 'node:crypto';
import type { IncomingMessage, ServerResponse } from 'node:http';

import { uuidPattern } from './claim.js';
import {
  agentContract,
  agentOperations,
  type AgentOperation,
  type RequestSchemaName,
} from './fakeApiContract.testing.js';
import {
  assertionOf,
  bearerPattern,
  checkAssertion,
  errorEnvelope,
  headerOf,
  heartbeatOf,
  httpDate,
  jsonBody,
  readBody,
  requestId,
} from './fakeApiProtocol.testing.js';
import {
  nowOf,
  tokenLifeMs,
  type Answer,
  type DoubleState,
  type Job,
  type LeaseState,
  type RecordedRequest,
  type ReplyPlan,
} from './fakeApiState.testing.js';

interface RequestCheck {
  readonly body: unknown;
  readonly idempotencyKey?: string;
  readonly authorization?: string;
  readonly errors: readonly string[];
}

interface KnownRoute {
  readonly operation: AgentOperation;
  readonly jobId?: string;
}

type Route = KnownRoute | { readonly operation: 'unknown' };

export async function serve(
  state: DoubleState,
  request: IncomingMessage,
  response: ServerResponse,
): Promise<void> {
  const raw = await readBody(request);
  const wire = {
    method: request.method ?? '',
    path: (request.url ?? '/').split('?')[0] ?? '/',
    idempotencyKey: headerOf(request, 'idempotency-key'),
    authorization: headerOf(request, 'authorization'),
  };
  const route = routeOf(wire.method, wire.path);
  const sink = violationSink(state, headerOf(request, 'x-double-probe'));
  if (route.operation === 'unknown') {
    refuseUnknown(state, response, sink, wire);
    return;
  }
  const check = checkRequest(state, route, wire, raw.toString('utf8'));
  const entry: RecordedRequest = {
    operation: route.operation,
    method: wire.method,
    path: wire.path,
    ...(wire.idempotencyKey === undefined ? {} : { idempotencyKey: wire.idempotencyKey }),
    ...(wire.authorization === undefined ? {} : { authorization: wire.authorization }),
    body: check.body,
    at: nowOf(state),
  };
  state.requests.push(entry);
  if (check.errors.length > 0) {
    refuseRequest(state, response, entry, sink, route, check, wire);
    return;
  }
  answerScripted(state, response, entry, sink, route, check);
}

interface Wire {
  readonly method: string;
  readonly path: string;
  readonly idempotencyKey: string | undefined;
  readonly authorization: string | undefined;
}

function refuseUnknown(
  state: DoubleState,
  response: ServerResponse,
  sink: string[],
  wire: Wire,
): void {
  const entry: RecordedRequest = {
    operation: 'unknown',
    method: wire.method,
    path: wire.path,
    ...(wire.idempotencyKey === undefined ? {} : { idempotencyKey: wire.idempotencyKey }),
    ...(wire.authorization === undefined ? {} : { authorization: wire.authorization }),
    at: nowOf(state),
  };
  state.requests.push(entry);
  sink.push(`request ${wire.method} ${wire.path}: no agent route of the contract matches`);
  answer(state, response, entry, sink, 'unknown', {
    kind: 'reply',
    status: 404,
    body: errorEnvelope('not_found', 'no such route', false),
    offContract: true,
  });
}

function refuseRequest(
  state: DoubleState,
  response: ServerResponse,
  entry: RecordedRequest,
  sink: string[],
  route: KnownRoute,
  check: RequestCheck,
  wire: Wire,
): void {
  for (const problem of check.errors) {
    sink.push(`request ${wire.method} ${wire.path}: ${problem}`);
  }
  const refusal: ReplyPlan =
    route.operation === 'token'
      ? errorPlan(401, 'unauthenticated', 'the request does not match the contract')
      : errorPlan(400, 'invalid_request', check.errors.join('; '));
  answer(state, response, entry, sink, route.operation, refusal);
}

function answerScripted(
  state: DoubleState,
  response: ServerResponse,
  entry: RecordedRequest,
  sink: string[],
  route: KnownRoute,
  check: RequestCheck,
): void {
  const script = takeScript(state, route.operation);
  if (script === undefined) {
    answer(state, response, entry, sink, route.operation, process(state, route, check));
    return;
  }
  if (script.kind === 'hang') {
    state.hung += 1;
    response.on('close', () => {
      state.hung -= 1;
    });
    return;
  }
  if (script.kind === 'lostAfterProcessing' || script.kind === 'truncate') {
    // The server processed the request; the answer never reaches the agent, or only its start.
    const plan = process(state, route, check);
    if (plan.kind === 'reply') {
      entry.status = plan.status;
    }
    if (script.kind === 'truncate') {
      response.writeHead(200, {
        date: httpDate(nowOf(state)),
        'content-type': 'application/json',
      });
      response.write('{"jo', () => response.destroy());
      return;
    }
    response.destroy();
    return;
  }
  answer(state, response, entry, sink, route.operation, planned(script));
}

/** A scripted answer as the reply plan the double writes. */
function planned(
  script: Exclude<Answer, { readonly kind: 'lostAfterProcessing' | 'truncate' | 'hang' }>,
): ReplyPlan {
  if (script.kind !== 'error') {
    return script;
  }
  const retryable = script.status === 429 || script.status >= 500;
  const retryAfter = script.retryAfter ?? (retryable ? '1' : undefined);
  return {
    kind: 'reply',
    status: script.status,
    body: errorEnvelope(
      script.code,
      script.message ?? 'scripted refusal',
      retryable,
      script.requestId ?? requestId(),
    ),
    ...(retryAfter === undefined ? {} : { headers: { 'retry-after': retryAfter } }),
  };
}

function routeOf(method: string, path: string): Route {
  if (method !== 'POST') {
    return { operation: 'unknown' };
  }
  if (path === '/v1/agents/token') {
    return { operation: 'token' };
  }
  if (path === '/v1/agents/jobs/claim') {
    return { operation: 'claim' };
  }
  const match = /^\/v1\/jobs\/([^/]+)\/heartbeat$/.exec(path);
  if (match !== null) {
    return { operation: 'heartbeat', jobId: match[1] ?? '' };
  }
  return { operation: 'unknown' };
}

function checkRequest(
  state: DoubleState,
  route: KnownRoute,
  headers: {
    readonly authorization: string | undefined;
    readonly idempotencyKey: string | undefined;
  },
  text: string,
): RequestCheck {
  const errors: string[] = [];
  if (route.operation === 'claim' || route.operation === 'heartbeat') {
    if (headers.authorization === undefined || !bearerPattern.test(headers.authorization)) {
      errors.push('Authorization is missing or is not a Bearer token');
    }
  }
  if (route.operation === 'claim') {
    const key = headers.idempotencyKey;
    if (key === undefined || key.length === 0 || key.length > 128) {
      errors.push('Idempotency-Key is missing or longer than 128 characters');
    }
    if (text !== '') {
      errors.push('a claim carries no request body');
    }
  }
  if (route.operation === 'heartbeat' && !uuidPattern.test(route.jobId ?? '')) {
    errors.push('the job id in the path is not a uuid');
  }
  const schema: RequestSchemaName | undefined =
    route.operation === 'token'
      ? 'AgentTokenRequest'
      : route.operation === 'heartbeat'
        ? 'JobHeartbeatRequest'
        : undefined;
  let body: unknown;
  if (schema !== undefined) {
    const parsed = jsonBody(text);
    if (!parsed.ok) {
      errors.push('the body is not JSON');
    } else {
      body = parsed.value;
      for (const problem of agentContract().requestErrors(schema, body)) {
        errors.push(problem);
      }
    }
  }
  return {
    body,
    ...(headers.idempotencyKey === undefined ? {} : { idempotencyKey: headers.idempotencyKey }),
    ...(headers.authorization === undefined ? {} : { authorization: headers.authorization }),
    errors,
  };
}

function violationSink(state: DoubleState, probeId: string | undefined): string[] {
  if (probeId === undefined) {
    return state.violations;
  }
  let list = state.probes.get(probeId);
  if (list === undefined) {
    list = [];
    state.probes.set(probeId, list);
  }
  return list;
}

function takeScript(state: DoubleState, operation: AgentOperation): Answer | undefined {
  if (operation === 'token') {
    return state.tokenScripts.shift();
  }
  if (operation === 'claim') {
    return state.claimScripts.shift();
  }
  return state.heartbeatScripts.shift();
}

function process(state: DoubleState, route: KnownRoute, check: RequestCheck): ReplyPlan {
  if (route.operation === 'token') {
    return exchangeToken(state, check.body);
  }
  const refused = authenticate(state, check.authorization);
  if (refused !== undefined) {
    return refused;
  }
  if (route.operation === 'claim') {
    return claim(state, check.idempotencyKey ?? '');
  }
  return heartbeat(state, route.jobId ?? '', check.body);
}

function exchangeToken(state: DoubleState, body: unknown): ReplyPlan {
  const assertion = assertionOf(body);
  if (assertion === undefined) {
    return errorPlan(401, 'unauthenticated', 'an assertion is required');
  }
  const verdict = checkAssertion(assertion, {
    identityId: state.options.identityId,
    publicKey: state.options.publicKey,
    nowSeconds: Math.floor(nowOf(state) / 1000),
  });
  if (!verdict.ok) {
    return errorPlan(401, 'unauthenticated', 'the assertion is not accepted');
  }
  if (state.identityRevoked) {
    return errorPlan(401, 'identity_revoked', 'the service identity was revoked');
  }
  if (state.usedJtis.has(verdict.jti)) {
    return errorPlan(401, 'unauthenticated', 'the assertion was already used');
  }
  state.usedJtis.add(verdict.jti);
  const token = `egt_${randomBytes(24).toString('base64url')}`;
  const expiresAt = nowOf(state) + tokenLifeMs;
  state.tokens.set(token, { expiresAt });
  return {
    kind: 'reply',
    status: 200,
    body: { token, expires_at: new Date(expiresAt).toISOString(), pool_id: state.poolId },
    headers: { 'cache-control': 'no-store' },
  };
}

function authenticate(
  state: DoubleState,
  authorization: string | undefined,
): ReplyPlan | undefined {
  const match = authorization === undefined ? null : /^Bearer (\S+)$/.exec(authorization);
  const issued = match === null ? undefined : state.tokens.get(match[1] ?? '');
  if (issued === undefined) {
    return errorPlan(401, 'unauthenticated', 'the bearer token is not one this server issued');
  }
  if (state.identityRevoked) {
    return errorPlan(401, 'identity_revoked', 'the service identity was revoked');
  }
  if (nowOf(state) >= issued.expiresAt) {
    return errorPlan(401, 'token_expired', 'the bearer token has expired');
  }
  return undefined;
}

function claim(state: DoubleState, idempotencyKey: string): ReplyPlan {
  const cached = state.replays.get(idempotencyKey);
  if (cached !== undefined) {
    return { kind: 'reply', status: 200, body: cached.body, offContract: cached.offContract };
  }
  const job = state.waiting.shift();
  if (job === undefined) {
    const empty: unknown = { job: null };
    state.replays.set(idempotencyKey, { body: empty, offContract: false });
    return { kind: 'reply', status: 200, body: empty };
  }
  job.epoch += 1;
  const lease: LeaseState = {
    leaseId: randomUUID(),
    epoch: job.epoch,
    expiresAt: nowOf(state) + state.leaseMs,
  };
  job.lease = lease;
  const body: unknown = {
    job: {
      job_id: job.jobId,
      lease_id: lease.leaseId,
      epoch: lease.epoch,
      expires_at: new Date(lease.expiresAt).toISOString(),
      heartbeat_interval_seconds: Math.max(1, Math.round(state.heartbeatMs / 1000)),
      job_spec: job.spec,
      producer_id: 'shard-1',
      shard: 1,
      manifest_hash: `sha256:${'a'.repeat(64)}`,
      disabled_kinds: [],
      attempt_offset: 0,
    },
  };
  state.replays.set(idempotencyKey, { body, offContract: job.offContractSpec });
  return { kind: 'reply', status: 200, body, offContract: job.offContractSpec };
}

function heartbeat(state: DoubleState, jobId: string, body: unknown): ReplyPlan {
  const job = state.jobs.get(jobId);
  if (job?.lease === undefined) {
    return errorPlan(404, 'not_found', 'no such job');
  }
  const beat = heartbeatOf(body);
  const lease = job.lease;
  const sameLease = beat.leaseId === lease.leaseId && beat.epoch === lease.epoch;
  if (job.finished) {
    if (sameLease && beat.status === 'finished') {
      return { kind: 'reply', status: 200, body: acceptedBeat(job, lease, 'finished') };
    }
    return errorPlan(409, 'job_finished', 'the job has already finished');
  }
  if (!sameLease) {
    return errorPlan(409, 'stale_lease', 'the lease is not the current one of this job');
  }
  if (nowOf(state) >= lease.expiresAt) {
    return errorPlan(409, 'stale_lease', 'the lease has expired');
  }
  lease.expiresAt = nowOf(state) + state.leaseMs;
  if (beat.status === 'finished') {
    job.finished = true;
  }
  return { kind: 'reply', status: 200, body: acceptedBeat(job, lease, beat.status ?? 'running') };
}

function acceptedBeat(job: Job, lease: LeaseState, beat: 'running' | 'finished'): unknown {
  return {
    job_id: job.jobId,
    lease_id: lease.leaseId,
    epoch: lease.epoch,
    state: beat === 'finished' ? 'finished' : 'running',
    expires_at: new Date(lease.expiresAt).toISOString(),
  };
}

function errorPlan(status: number, code: string, message: string): ReplyPlan {
  const retryable = status === 429 || status >= 500;
  return {
    kind: 'reply',
    status,
    body: errorEnvelope(code, message, retryable),
    ...(retryable ? { headers: { 'retry-after': '1' } } : {}),
  };
}

function answer(
  state: DoubleState,
  response: ServerResponse,
  entry: RecordedRequest,
  sink: string[],
  operation: AgentOperation | 'unknown',
  plan: ReplyPlan,
): void {
  if (plan.kind === 'gateway') {
    entry.status = plan.status;
    response.writeHead(plan.status, {
      date: httpDate(nowOf(state)),
      'content-type': 'text/plain',
      'x-request-id': requestId(),
    });
    response.end('Bad Gateway');
    return;
  }
  if (plan.kind === 'destroy') {
    response.destroy();
    return;
  }
  if (plan.offContract !== true && operation !== 'unknown') {
    const errors = agentContract().responseErrors(
      agentOperations[operation],
      plan.status,
      plan.body,
    );
    for (const problem of errors) {
      sink.push(`answer ${operation} ${String(plan.status)}: ${problem}`);
    }
  }
  entry.status = plan.status;
  const headers: Record<string, string> = {
    date: httpDate(nowOf(state)),
    'x-request-id': requestId(),
    ...plan.headers,
  };
  if (plan.body === undefined) {
    response.writeHead(plan.status, headers);
    response.end();
    return;
  }
  headers['content-type'] = 'application/json';
  response.writeHead(plan.status, headers);
  response.end(JSON.stringify(plan.body));
}
