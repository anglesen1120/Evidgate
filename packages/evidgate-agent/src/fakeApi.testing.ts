// A real HTTP server on 127.0.0.1 standing in for the API: every request is checked against the
// OpenAPI component schemas, every answer it sends goes through the response validator, and the
// agent's ES256 assertion, bearer token, Idempotency-Key and the server clock are enforced.
import { randomUUID } from 'node:crypto';
import { createServer, type Server } from 'node:http';

import { agentContract } from './fakeApiContract.testing.js';
import { serve } from './fakeApiHandler.testing.js';
import {
  createState,
  type Answer,
  type DoubleOptions,
  type DoubleState,
  type FakeApi,
  type ProbeInit,
  type ProbeResult,
} from './fakeApiState.testing.js';

export type {
  Answer,
  DoubleOptions,
  FakeApi,
  LeaseView,
  ProbeResult,
  RecordedRequest,
} from './fakeApiState.testing.js';

/** The server, listening on a random loopback port. */
export async function openDouble(options: DoubleOptions): Promise<FakeApi> {
  const state = createState(options);
  const server = createServer((request, response) => {
    state.serving += 1;
    response.on('close', () => {
      state.serving -= 1;
    });
    serve(state, request, response).catch(() => {
      response.destroy();
    });
  });
  await new Promise<void>((resolve) => {
    server.listen(0, '127.0.0.1', resolve);
  });
  const address = server.address();
  if (address === null || typeof address === 'string') {
    throw new Error('the double did not get a loopback port');
  }
  const url = `http://127.0.0.1:${String(address.port)}`;
  const client: typeof fetch = async (input, init) => {
    state.clientPending += 1;
    try {
      return await fetch(input, init);
    } finally {
      state.clientPending -= 1;
    }
  };
  return apiOf(state, server, url, client);
}

function apiOf(state: DoubleState, server: Server, url: string, client: typeof fetch): FakeApi {
  const scripted = (queue: Answer[], answer: Answer, times: number): void => {
    for (let index = 0; index < times; index += 1) {
      queue.push(answer);
    }
  };
  return {
    url,
    requests: state.requests,
    violations: state.violations,
    contract: agentContract(),
    fetch: client,
    // A request that is never answered must not stop the clock that has to end it.
    busy: () => state.serving > state.hung || state.clientPending > state.hung,
    enqueue: (spec, jobOptions = {}) => {
      const job = {
        jobId: randomUUID(),
        spec,
        offContractSpec: jobOptions.offContractSpec === true,
        epoch: 0,
        finished: false,
      };
      state.jobs.set(job.jobId, job);
      state.waiting.push(job);
      return job.jobId;
    },
    scriptClaim: (answer, times = 1) => {
      scripted(state.claimScripts, answer, times);
    },
    scriptHeartbeat: (answer, times = 1) => {
      scripted(state.heartbeatScripts, answer, times);
    },
    scriptToken: (answer, times = 1) => {
      scripted(state.tokenScripts, answer, times);
    },
    revokeIdentity: () => {
      state.identityRevoked = true;
    },
    claims: () => state.requests.filter((entry) => entry.operation === 'claim'),
    heartbeats: () => state.requests.filter((entry) => entry.operation === 'heartbeat'),
    tokens: () => state.requests.filter((entry) => entry.operation === 'token'),
    issuedTokens: () => [...state.tokens.keys()],
    lease: (jobId) => {
      const job = state.jobs.get(jobId);
      if (job?.lease === undefined) {
        return undefined;
      }
      return {
        jobId,
        leaseId: job.lease.leaseId,
        epoch: job.lease.epoch,
        expiresAt: job.lease.expiresAt,
        finished: job.finished,
      };
    },
    probe: (method, path, init) => probe(state, url, method, path, init),
    close: () => closeDouble(state, server),
  };
}

async function closeDouble(state: DoubleState, server: Server): Promise<void> {
  server.closeAllConnections();
  await new Promise<void>((resolve) => {
    server.close(() => resolve());
  });
  if (state.violations.length > 0) {
    throw new Error(`the client broke the contract:\n${state.violations.join('\n')}`);
  }
}

async function probe(
  state: DoubleState,
  url: string,
  method: string,
  path: string,
  init: ProbeInit = {},
): Promise<ProbeResult> {
  const id = `probe-${randomUUID()}`;
  const response = await fetch(`${url}${path}`, {
    method,
    headers: { ...init.headers, 'x-double-probe': id },
    ...(init.body === undefined ? {} : { body: init.body }),
  });
  const text = await response.text();
  let body: unknown = text;
  try {
    const parsed: unknown = JSON.parse(text);
    body = parsed;
  } catch {
    // A non-JSON answer stays text.
  }
  const violations = state.probes.get(id) ?? [];
  state.probes.delete(id);
  return { status: response.status, body, violations };
}
