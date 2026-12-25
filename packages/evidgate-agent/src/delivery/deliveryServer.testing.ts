// A fake of the two agent routes delivery uses: POST /v1/runs/{r}/events and
// POST /v1/runs/{r}/finalize. It records every request, stores events by event_id (the
// server's dedupe), checks the job's lease fields and finalize's body, and lets a test script
// 429/503/cut/401/409 answers per route.
import { gunzipSync } from 'node:zlib';

import { errorEnvelope } from '../fakeApiProtocol.testing.js';

import type { ClaimedJob } from '../claim.js';
import type { DeliveryServer } from './types.js';

export type DeliveryRoute = 'events' | 'finalize';

export type DeliveryFault =
  | {
      readonly kind: 'status';
      readonly status: number;
      readonly code?: string;
      readonly retryable?: boolean;
      readonly headers?: Readonly<Record<string, string>>;
    }
  /** The connection is lost; `after` applies the request first, like an answer lost on the way back. */
  | { readonly kind: 'cut'; readonly after?: true };

export interface DeliveryRequest {
  readonly route: DeliveryRoute;
  readonly path: string;
  readonly headers: Readonly<Record<string, string>>;
  /** The body as text, gunzipped when the client compressed it. */
  readonly body: string;
  /** The parsed body, `undefined` when it was not JSON. */
  readonly json: unknown;
  readonly reply: number | 'cut';
}

export interface FinalizeCall {
  readonly body: Record<string, unknown>;
  readonly idempotencyKey: string;
}

export interface DeliveryServerDouble {
  readonly server: DeliveryServer;
  /** The transport under test; wrap it in the lease gate the way delivery does. */
  readonly fetch: typeof fetch;
  /** Every request in arrival order, including retried and cut ones. */
  readonly requests: readonly DeliveryRequest[];
  /** `event_id` → times the server stored it (always 1 for an id that was applied). */
  readonly stored: ReadonlyMap<string, number>;
  /** Every event the server stored, accepted order. */
  readonly events: readonly Record<string, unknown>[];
  /** Every finalize the server accepted. */
  readonly finalizes: readonly FinalizeCall[];
  /** Request fields the contract refuses; a clean run leaves this empty. */
  readonly violations: readonly string[];
  readonly refusedCalls: () => number;
  readonly tokenCalls: () => number;
  script(route: DeliveryRoute, ...faults: readonly DeliveryFault[]): void;
}

interface MutableRequest {
  readonly route: DeliveryRoute;
  readonly path: string;
  readonly headers: Record<string, string>;
  readonly body: string;
  readonly json: unknown;
  reply: number | 'cut';
}

const defaultCode: Readonly<Record<number, string>> = {
  401: 'unauthorized',
  409: 'stale_lease',
  429: 'rate_limited',
  503: 'unavailable',
};

/** A fake server for one job's delivery: `apiUrl` includes the `/v1` prefix the client adds. */
export function createDeliveryServerDouble(o: {
  readonly claim: ClaimedJob;
  readonly runId: string;
}): DeliveryServerDouble {
  const { claim, runId } = o;
  const apiUrl = 'http://evidgate.test';
  const eventsPrefix = `/v1/runs/${runId}/events`;
  const finalizePrefix = `/v1/runs/${runId}/finalize`;
  const requests: MutableRequest[] = [];
  const scripts: Record<DeliveryRoute, DeliveryFault[]> = { events: [], finalize: [] };
  const stored = new Map<string, number>();
  const events: Record<string, unknown>[] = [];
  const finalizes: FinalizeCall[] = [];
  const violations: string[] = [];
  let refused = 0;
  let tokenCalls = 0;

  const fakeFetch: typeof fetch = async (input, init) => {
    const request = input instanceof Request ? input : new Request(input, init);
    const url = new URL(request.url);
    const route = routeOf(url.pathname, eventsPrefix, finalizePrefix);
    const body = await readText(request);
    const record: MutableRequest = {
      route: route ?? 'events',
      path: url.pathname,
      headers: Object.fromEntries(request.headers.entries()),
      body,
      json: tryJson(body),
      reply: 0,
    };
    requests.push(record);
    if (route === undefined) {
      record.reply = 404;
      return answer(404, errorEnvelope('not_found', 'no such route', false), {});
    }
    if (record.headers['authorization'] !== `Bearer tk-${String(refused)}`) {
      record.reply = 401;
      return answer(401, errorEnvelope('unauthorized', 'bad token', false), {});
    }
    const fault = scripts[route].shift();
    if (fault?.kind === 'status') {
      record.reply = fault.status;
      const code = fault.code ?? defaultCode[fault.status] ?? 'refused';
      return answer(
        fault.status,
        errorEnvelope(code, 'scripted refusal', fault.retryable ?? false),
        fault.headers ?? {},
      );
    }
    if (fault?.kind === 'cut' && fault.after !== true) {
      record.reply = 'cut';
      throw new TypeError('fetch failed');
    }
    const response = route === 'events' ? applyEvents(record) : applyFinalize(record);
    if (fault?.kind === 'cut') {
      record.reply = 'cut';
      throw new TypeError('fetch failed');
    }
    return response;
  };

  function applyEvents(record: MutableRequest): Response {
    const batch = record.json;
    const list =
      typeof batch === 'object' && batch !== null && !Array.isArray(batch)
        ? (batch as Record<string, unknown>)['events']
        : undefined;
    if (!Array.isArray(list)) {
      violations.push('events body without an events array');
      record.reply = 422;
      return answer(422, errorEnvelope('event_invalid', 'bad body', false), {});
    }
    const acks: Record<string, unknown>[] = [];
    let accepted = 0;
    let duplicates = 0;
    const fresh: Record<string, unknown>[] = [];
    for (let index = 0; index < list.length; index += 1) {
      const raw: unknown = list[index];
      const event =
        typeof raw === 'object' && raw !== null && !Array.isArray(raw)
          ? (raw as Record<string, unknown>)
          : {};
      const id = event['event_id'];
      if (
        typeof id !== 'string' ||
        event['job_id'] !== claim.jobId ||
        event['epoch'] !== claim.epoch ||
        event['producer_id'] !== claim.producerId
      ) {
        violations.push(`event ${String(index)} does not belong to the claim`);
        record.reply = 422;
        return answer(422, errorEnvelope('event_invalid', 'foreign event', false), {});
      }
      if (stored.has(id)) {
        duplicates += 1;
        acks.push({ index, event_id: id, ack: 'duplicate' });
      } else {
        accepted += 1;
        fresh.push(event);
        acks.push({ index, event_id: id, ack: 'accepted' });
      }
    }
    for (const event of fresh) {
      const id = event['event_id'];
      if (typeof id === 'string') {
        stored.set(id, 1);
      }
      events.push(event);
    }
    record.reply = 200;
    return answer(200, { accepted, duplicates, acks }, {});
  }

  function applyFinalize(record: MutableRequest): Response {
    const body = record.json;
    const key = record.headers['idempotency-key'] ?? '';
    const problem = finalizeProblem(body, key);
    if (problem !== undefined) {
      violations.push(problem);
      record.reply = 422;
      return answer(422, errorEnvelope('request_invalid', problem, false), {});
    }
    finalizes.push({ body: body as Record<string, unknown>, idempotencyKey: key });
    record.reply = 202;
    return new Response(null, { status: 202 });
  }

  return {
    fetch: fakeFetch,
    server: {
      apiUrl,
      bearer: {
        token() {
          tokenCalls += 1;
          return Promise.resolve(`tk-${String(refused)}`);
        },
        refused() {
          refused += 1;
          return Promise.resolve();
        },
      },
    },
    requests,
    stored,
    events,
    finalizes,
    violations,
    refusedCalls: () => refused,
    tokenCalls: () => tokenCalls,
    script(route, ...faults) {
      scripts[route].push(...faults);
    },
  };

  function finalizeProblem(body: unknown, key: string): string | undefined {
    if (key === '') {
      return 'finalize without an Idempotency-Key';
    }
    if (typeof body !== 'object' || body === null || Array.isArray(body)) {
      return 'finalize body is not an object';
    }
    const b = body as Record<string, unknown>;
    const allowed = new Set([
      'producer_id',
      'shard',
      'last_sequence',
      'count',
      'manifest_hash',
      'stopped_by',
    ]);
    for (const name of Object.keys(b)) {
      if (!allowed.has(name)) {
        return `finalize has an unexpected member ${name}`;
      }
    }
    if (b['producer_id'] !== claim.producerId) {
      return 'finalize producer_id is not the claim producer';
    }
    if (b['shard'] !== claim.shard) {
      return 'finalize shard is not the claim shard';
    }
    if (b['manifest_hash'] !== claim.manifestHash) {
      return 'finalize manifest_hash is not the claim manifest';
    }
    const last = b['last_sequence'];
    const count = b['count'];
    if (typeof last !== 'number' || !Number.isSafeInteger(last) || last < 0) {
      return 'finalize last_sequence is not a non-negative integer';
    }
    if (typeof count !== 'number' || !Number.isSafeInteger(count) || count < 0) {
      return 'finalize count is not a non-negative integer';
    }
    const stopped = b['stopped_by'];
    if (stopped !== undefined && stopped !== 'shard_timeout' && stopped !== 'setup_error') {
      return 'finalize stopped_by is not a closed value';
    }
    return undefined;
  }
}

function routeOf(path: string, events: string, finalize: string): DeliveryRoute | undefined {
  if (path === events) {
    return 'events';
  }
  if (path === finalize) {
    return 'finalize';
  }
  return undefined;
}

async function readText(request: Request): Promise<string> {
  const raw = Buffer.from(await request.arrayBuffer());
  const gzip = request.headers.get('content-encoding') === 'gzip';
  return (gzip ? gunzipSync(raw) : raw).toString('utf8');
}

function tryJson(text: string): unknown {
  try {
    return JSON.parse(text);
  } catch {
    return undefined;
  }
}

function answer(
  status: number,
  body: unknown,
  headers: Readonly<Record<string, string>>,
): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json', ...headers },
  });
}
