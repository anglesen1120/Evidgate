// A virtual clock and an in-memory Evidgate that answers the routes the generator calls.
import { createHash } from 'node:crypto';
import { gunzipSync } from 'node:zlib';

import { resetSecrets } from '@evidgate/cli/shared';

import type { Clock, Runtime } from './runtime.js';

export const start = Date.parse('2026-01-05T10:00:00.000Z');

/** Time moves only when every pending promise has settled, to the earliest sleeper. */
export function virtualClock(): Clock {
  let now = start;
  const timers: { at: number; wake: () => void }[] = [];
  let armed = false;
  const arm = (): void => {
    if (!armed && timers.length > 0) {
      armed = true;
      setImmediate(() => {
        armed = false;
        timers.sort((a, b) => a.at - b.at);
        const next = timers.shift();
        if (next !== undefined) {
          now = next.at;
          next.wake();
        }
        arm();
      });
    }
  };
  return {
    now: () => now,
    sleep: (milliseconds) =>
      new Promise((resolve) => {
        timers.push({ at: now + milliseconds, wake: resolve });
        arm();
      }),
  };
}

export function uuidFrom(index: number): string {
  return `00000000-0000-4000-8000-${index.toString(16).padStart(12, '0')}`;
}

export interface SentEvent {
  readonly event_id: string;
  readonly producer_id: string;
  readonly sequence: number;
  readonly execution_key: string;
  readonly attempt_no: number;
  readonly type: string;
}

export interface EventsCall {
  readonly runId: string;
  readonly projectId: string;
  readonly events: readonly SentEvent[];
  /** Virtual milliseconds after the clock's start. */
  readonly at: number;
}

export interface FakeHooks {
  /** A scripted answer for one events POST; undefined lets the fake store the batch. */
  readonly events?: (call: EventsCall, index: number) => Response | undefined;
  /** How long an events answer takes, in virtual milliseconds. */
  readonly delay?: (index: number) => number;
}

export function errorAnswer(
  status: number,
  code: string,
  headers: Record<string, string> = {},
  message = 'refused',
): Response {
  return Response.json(
    { error: { code, message, request_id: 'req-1', retryable: status !== 403 } },
    { status, headers },
  );
}

export class FakeServer {
  readonly urls: string[] = [];
  readonly calls: EventsCall[] = [];
  readonly manifests: unknown[] = [];
  readonly finalizes: { runId: string; body: unknown }[] = [];
  private readonly stored = new Set<string>();
  private readonly runProjects = new Map<string, string>();

  constructor(
    private readonly clock: Clock,
    private readonly hooks: FakeHooks = {},
  ) {}

  readonly fetch: typeof fetch = async (input, init) => {
    const request = new Request(input, init);
    const { pathname } = new URL(request.url);
    this.urls.push(pathname);
    const bytes = Buffer.from(await request.arrayBuffer());
    const raw = request.headers.get('content-encoding') === 'gzip' ? gunzipSync(bytes) : bytes;
    const body: unknown = JSON.parse(raw.toString('utf8'));
    const [, , resource, id, action] = pathname.split('/');
    if (resource === 'ci') {
      const expires_at = '2026-01-05T11:00:00.000Z';
      const token = `run-token-${createHash('sha256').update(raw).digest('hex')}`;
      return Response.json({ token, expires_at, project_id: uuidFrom(1) });
    }
    if (resource === 'projects' && action === 'manifests') {
      this.manifests.push(body);
      const manifest_hash = `sha256:${createHash('sha256').update(raw).digest('hex')}`;
      const manifest_id = uuidFrom(1000 + this.manifests.length);
      return Response.json({ manifest_id, manifest_hash }, { status: 201 });
    }
    if (resource === 'projects' && action === 'runs') {
      const runId = uuidFrom(2000 + this.runProjects.size);
      this.runProjects.set(runId, id ?? '');
      return Response.json({ run_id: runId, state: 'queued' }, { status: 201 });
    }
    if (action === 'finalize') {
      this.finalizes.push({ runId: id ?? '', body });
      return Response.json({ status: 'reconcile_accepted' }, { status: 202 });
    }
    return this.ingest(id ?? '', body as { events: SentEvent[] });
  };

  private async ingest(runId: string, { events }: { events: SentEvent[] }): Promise<Response> {
    const index = this.calls.length;
    const at = this.clock.now() - start;
    const call = { runId, projectId: this.runProjects.get(runId) ?? '', events, at };
    this.calls.push(call);
    const wait = this.hooks.delay?.(index) ?? 0;
    if (wait > 0) {
      await this.clock.sleep(wait);
    }
    const scripted = this.hooks.events?.(call, index);
    if (scripted !== undefined) {
      return scripted;
    }
    if (events.length > 500) {
      return errorAnswer(413, 'batch_too_large');
    }
    const acks = events.map((event, position) => {
      const key = `${runId}/${event.event_id}`;
      const ack = this.stored.has(key) ? 'duplicate' : 'accepted';
      this.stored.add(key);
      return { index: position, event_id: event.event_id, ack };
    });
    const accepted = acks.filter((entry) => entry.ack === 'accepted').length;
    return Response.json({ accepted, duplicates: acks.length - accepted, acks });
  }
}

export interface TenantInput {
  readonly name: string;
  readonly role: 'burst' | 'quota';
  readonly producers: number;
  readonly number: number;
}

export function tenantEntry({ name, role, producers, number }: TenantInput) {
  return {
    name,
    synthetic: true,
    role,
    producers,
    projectId: uuidFrom(number * 10),
    suiteRevisionId: uuidFrom(number * 10 + 1),
    caseRevisionId: uuidFrom(number * 10 + 2),
    caseId: uuidFrom(number * 10 + 3),
    environmentRevisionId: uuidFrom(number * 10 + 4),
    targetEnv: 'staging',
    tokenEnv: `EVIDGATE_LOAD_TOKEN_${number}`,
  };
}

export const defaultTenants = [
  tenantEntry({ name: 'org-a', role: 'burst', producers: 3, number: 1 }),
  tenantEntry({ name: 'org-b', role: 'burst', producers: 1, number: 2 }),
  tenantEntry({ name: 'org-q', role: 'quota', producers: 1, number: 3 }),
];

export const ingestTokens: Readonly<Record<string, string>> = {
  EVIDGATE_LOAD_TOKEN_1: 'synthetic-ingest-token-one',
  EVIDGATE_LOAD_TOKEN_2: 'synthetic-ingest-token-two',
  EVIDGATE_LOAD_TOKEN_3: 'synthetic-ingest-token-three',
};

export interface Harness {
  readonly runtime: Runtime;
  readonly server: FakeServer;
  readonly files: Map<string, string>;
  readonly out: string[];
  readonly err: string[];
}

export function harness(
  options: {
    readonly hooks?: FakeHooks;
    readonly tenants?: readonly unknown[];
    readonly env?: Readonly<Record<string, string>>;
  } = {},
): Harness {
  resetSecrets();
  const clock = virtualClock();
  const server = new FakeServer(clock, options.hooks);
  const fixture = JSON.stringify({ tenants: options.tenants ?? defaultTenants });
  const files = new Map([['f.json', fixture]]);
  const out: string[] = [];
  const err: string[] = [];
  let ids = 100_000;
  const runtime: Runtime = {
    fetch: server.fetch,
    clock,
    random: () => 0,
    uuid: () => uuidFrom((ids += 1)),
    env: options.env ?? ingestTokens,
    readFile: (path) => Promise.resolve(files.get(path) ?? ''),
    writeFile: (path, text) => {
      files.set(path, text);
      return Promise.resolve();
    },
    stdout: (text) => out.push(text),
    stderr: (text) => err.push(text),
  };
  return { runtime, server, files, out, err };
}

export function burstArgs(events: number, batchSize: number): string[] {
  const target = ['--host', '127.0.0.1:8080', '--synthetic-tenant', '--fixture', 'f.json'];
  const load = ['--events', String(events), '--window', '60s', '--batch-size', String(batchSize)];
  return ['burst', ...target, ...load, '--output', 'result.json'];
}
