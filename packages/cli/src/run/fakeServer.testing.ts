// A real loopback HTTP server for the `run` specs: the routes one local run walks, with the
// server's replay rules (manifest by bytes, run by idempotency key, events by event id).
//
// This file is not a spec: the shared Vitest base collects `src/**/*.test.ts` only, and
// tsconfig.json excludes it from the emitting project.
import { createHash, randomUUID } from 'node:crypto';
import { once } from 'node:events';
import { createServer, type IncomingMessage, type ServerResponse } from 'node:http';
import { gunzipSync } from 'node:zlib';

import { exchangeBody } from '../commands/devExchange.testing.js';
import { member, page, revision } from '../commands/manifestsBuild.testing.js';

export const mintedToken = ['egt', 'local', 'run', 'minted'].join('_');
export { revision };

export interface SeenRequest {
  readonly method: string;
  readonly path: string;
  readonly key: string | undefined;
  readonly body: Buffer;
}

export interface FakeEvent {
  readonly event_id: string;
  readonly type: string;
  readonly execution_key?: string;
  readonly attempt_no: number;
  readonly status?: string;
}

export interface FakeRun {
  readonly id: string;
  readonly key: string;
  readonly manifestId: string;
  /** Every event stored once, in arrival order. */
  readonly events: FakeEvent[];
  /** Every finalize body received, in arrival order. */
  readonly finalizeBodies: Array<Record<string, unknown>>;
  finalized: boolean;
}

/** Scripted faults; each is read at the moment its request arrives. */
export interface Faults {
  /** `store-then-cut` stores the first batch, loses its ack and cuts every later one. */
  events?: 'store-then-cut' | 'unknown-key' | undefined;
  create?: 'invalid-body' | 'not-queued' | undefined;
  /** Runs when a run create arrives, after the run exists and before the answer. */
  onCreate?: (() => Promise<void>) | undefined;
  /** Refuse every finalize with a non-retryable 500 until the spec clears it. */
  finalize?: 'fail' | undefined;
}

export interface FakeServer {
  readonly url: string;
  readonly requests: SeenRequest[];
  readonly runs: FakeRun[];
  readonly uploads: string[];
  readonly faults: Faults;
  /** What `GET /v1/runs/{r}/decision` answers with; `pending` unless a spec changes it. */
  readonly decision: { runState: string };
  close(): Promise<void>;
}

interface State extends Omit<FakeServer, 'url' | 'close'> {
  url: string;
  readonly members: number;
  readonly manifests: Map<string, string>;
  readonly sizes: Map<string, number>;
}

function send(response: ServerResponse, status: number, body?: unknown): void {
  response.writeHead(status, { 'content-type': 'application/json' });
  response.end(body === undefined ? undefined : JSON.stringify(body));
}

function refuse(response: ServerResponse, status: number, code: string): void {
  send(response, status, {
    error: { code, message: code, request_id: 'req-fake', retryable: false },
  });
}

function createRun(state: State, seen: SeenRequest): FakeRun {
  const body = JSON.parse(seen.body.toString('utf8')) as { manifest_id: string };
  const existing = state.runs.find((run) => run.key === seen.key);
  if (existing !== undefined) return existing;
  const run: FakeRun = {
    id: randomUUID(),
    key: seen.key ?? '',
    manifestId: body.manifest_id,
    events: [],
    finalizeBodies: [],
    finalized: false,
  };
  state.runs.push(run);
  return run;
}

function storeEvents(run: FakeRun, body: Buffer): unknown {
  const { events } = JSON.parse(body.toString('utf8')) as { events: FakeEvent[] };
  const acks = events.map((event, index) => {
    const known = run.events.some((stored) => stored.event_id === event.event_id);
    if (!known) run.events.push(event);
    return { index, event_id: event.event_id, ack: known ? 'duplicate' : 'accepted' };
  });
  return {
    batch_id: randomUUID(),
    accepted: acks.filter((ack) => ack.ack === 'accepted').length,
    duplicates: acks.filter((ack) => ack.ack === 'duplicate').length,
    acks,
  };
}

function answerEvents(
  state: State,
  run: FakeRun,
  seen: SeenRequest,
  response: ServerResponse,
): void {
  // Like the real server, a key that names no planned test is refused; the reporter's
  // run notes of a suite without a recorded test carry the all-zero one.
  const unplanned = seen.body.includes(`"execution_key":"${'0'.repeat(64)}"`);
  if (state.faults.events === 'unknown-key' || unplanned) {
    refuse(response, 422, 'unknown_execution_key');
    return;
  }
  const answer = storeEvents(run, seen.body);
  if (state.faults.events === 'store-then-cut') {
    response.socket?.destroy();
    return;
  }
  send(response, 200, answer);
}

function answerUpload(state: State, seen: SeenRequest, response: ServerResponse): void {
  if (seen.path === '/v1/artifacts/upload-url') {
    const body = JSON.parse(seen.body.toString('utf8')) as { bytes: number; sha256: string };
    const id = randomUUID();
    send(response, 201, {
      artifact_id: id,
      object_key: `pending/org/${id}`,
      upload_url: `${state.url}/store/${id}?X-Amz-Signature=fake`,
      required_headers: {
        'Content-Length': String(body.bytes),
        'x-amz-checksum-sha256': Buffer.from(body.sha256.slice(7), 'hex').toString('base64'),
      },
      expires_at: new Date(Date.now() + 600_000).toISOString(),
    });
  } else if (seen.method === 'PUT') {
    state.uploads.push(seen.path);
    state.sizes.set(seen.path.split('/')[2] ?? '', seen.body.length);
    send(response, 200);
  } else {
    const id = seen.path.split('/')[3] ?? '';
    send(response, 200, { artifact_id: id, state: 'ready', bytes: state.sizes.get(id) });
  }
}

async function route(state: State, seen: SeenRequest, response: ServerResponse): Promise<void> {
  const { method, path } = seen;
  if (path === '/v1/ci/token') {
    send(response, 200, exchangeBody(mintedToken));
    return;
  }
  if (path.startsWith('/v1/artifacts/') || path.startsWith('/store/')) {
    answerUpload(state, seen, response);
    return;
  }
  if (method === 'GET' && path.endsWith('/execution-plan')) {
    const members = Array.from({ length: state.members }, (_, index) => member(index + 1));
    send(response, 200, page(members));
    return;
  }
  if (path.endsWith('/manifests')) {
    const hash = createHash('sha256').update(seen.body).digest('hex');
    const id = state.manifests.get(hash) ?? randomUUID();
    state.manifests.set(hash, id);
    send(response, 201, { manifest_id: id, manifest_hash: `sha256:${hash}` });
    return;
  }
  if (path.endsWith('/runs')) {
    const run = createRun(state, seen);
    await state.faults.onCreate?.();
    if (state.faults.create === 'invalid-body') send(response, 201, { state: 'queued' });
    else {
      const stateName = state.faults.create === 'not-queued' ? 'completed' : 'queued';
      send(response, 201, { run_id: run.id, state: stateName, unverified_ref: false });
    }
    return;
  }
  const run = state.runs.find((candidate) => path.startsWith(`/v1/runs/${candidate.id}/`));
  if (run === undefined) refuse(response, 404, 'not_found');
  else if (method === 'GET' && path.endsWith('/decision')) {
    send(response, 200, { run_state: state.decision.runState });
  } else if (path.endsWith('/events')) answerEvents(state, run, seen, response);
  else if (state.faults.finalize === 'fail') refuse(response, 500, 'internal_error');
  else {
    run.finalizeBodies.push(
      seen.body.length === 0
        ? {}
        : (JSON.parse(seen.body.toString('utf8')) as Record<string, unknown>),
    );
    run.finalized = true;
    send(response, 202);
  }
}

async function readBody(request: IncomingMessage): Promise<Buffer> {
  const chunks: Buffer[] = [];
  for await (const chunk of request) chunks.push(chunk as Buffer);
  const body = Buffer.concat(chunks);
  return request.headers['content-encoding'] === 'gzip' ? gunzipSync(body) : body;
}

/** `members` is the size of the suite revision: cases `member(1)` to `member(members)`. */
export async function startFakeServer(members: number): Promise<FakeServer> {
  const state: State = {
    url: '',
    members,
    requests: [],
    runs: [],
    uploads: [],
    faults: {},
    decision: { runState: 'pending' },
    manifests: new Map(),
    sizes: new Map(),
  };
  const server = createServer((request, response) => {
    void readBody(request).then(async (body) => {
      const key = request.headers['idempotency-key'];
      const seen: SeenRequest = {
        method: request.method ?? '',
        path: new URL(request.url ?? '/', 'http://127.0.0.1').pathname,
        key: typeof key === 'string' ? key : undefined,
        body,
      };
      state.requests.push(seen);
      await route(state, seen, response);
    });
  });
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  const address = server.address();
  if (address === null || typeof address === 'string') throw new Error('no port');
  state.url = `http://127.0.0.1:${String(address.port)}`;
  return {
    ...state,
    url: state.url,
    decision: state.decision,
    close: async () => {
      const closed = once(server, 'close');
      server.closeAllConnections();
      server.close();
      await closed;
    },
  };
}
