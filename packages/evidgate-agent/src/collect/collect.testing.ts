// Shared fixtures for the collection specs: a temp workspace and spool, untrusted request files,
// a scripted upload server (upload-url, PUT, complete) and a lease gate over the virtual clock.
import { randomUUID } from 'node:crypto';
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';

import { attachmentRequestsDirectory, type ArtifactKind, type Bearer } from '@evidgate/cli/shared';
import { afterEach } from 'vitest';

import type { ClaimedJob } from '../claim.js';
import { createLeaseGate, type LeaseGate } from '../delivery/gate.js';
import { createFakeClock, type FakeClock } from '../fakeClock.testing.js';
import type { JobPlan } from '../jobspec.js';
import { createLogSink, type LogSink } from '../logSink.testing.js';
import type { CollectInput } from './collect.js';

export const RUN_ID = '3f1c2b4a-5d6e-4f70-8192-a3b4c5d6e7f8';
export const PRODUCER_ID = 'shard-1';
export const EXECUTION_KEY = 'a3'.repeat(32);
export const API_URL = 'http://127.0.0.1:9';
const JOB_ID = '0192f0c1-0000-7000-8000-00000000b001';
const LEASE_ID = '0192f0c1-0000-7000-8000-00000000c001';
// Assembled at runtime so no token-shaped literal is stored in a spec.
const bearerToken = ['collect', 'test', 'token'].join('-');
const defaultDeadlineMs = 60_000;

export interface ServerCall {
  readonly method: string;
  readonly url: string;
  readonly json: unknown;
}

export type ServerOverride = (call: ServerCall) => Response | Promise<Response> | undefined;

export interface FakeServer {
  readonly fetch: typeof fetch;
  readonly calls: readonly ServerCall[];
  /** Runs before the default answer; returning `undefined` falls through to it. */
  override(handler: ServerOverride | undefined): void;
}

export interface CollectOptions {
  readonly maxBytes?: number;
  readonly kinds?: readonly ArtifactKind[];
  readonly allowPaths?: readonly string[];
  readonly defaultSensitivity?: 'normal' | 'sensitive';
  readonly disabledKinds?: readonly string[];
  readonly holdsSecrets?: boolean;
  readonly attemptOffset?: number;
  readonly deadline?: number;
}

export interface RequestOverrides {
  readonly placeholderId?: string;
  readonly runId?: string;
  readonly producerId?: string;
  readonly executionKey?: string;
  readonly attemptNo?: number;
  readonly kind?: ArtifactKind;
  readonly mediaType?: string;
  readonly file?: string;
}

export interface CollectWorld {
  readonly root: string;
  readonly workspaceDirectory: string;
  readonly spoolDirectory: string;
  readonly checkoutDirectory: string;
  readonly requestsDirectory: string;
  readonly log: LogSink;
  readonly clock: FakeClock;
  readonly server: FakeServer;
  readonly gate: LeaseGate;
  readonly controller: AbortController;
  input(overrides?: Partial<CollectInput>): CollectInput;
  /** Writes a file under the checkout and answers its `/workspace/checkout/...` container path. */
  writeCheckout(relative: string, content: string | Uint8Array): Promise<string>;
  /** The host path of a checkout-relative name. */
  hostPath(relative: string): string;
  /** Writes one valid request for `file`; answers the placeholder id. */
  request(file: string, overrides?: RequestOverrides, fileName?: string): Promise<string>;
  /** Writes raw bytes as one request file of the given base name. */
  writeRawRequest(fileName: string, content: string | Uint8Array): Promise<void>;
  /** Log entries carrying `code`. */
  logWithCode(code: string): Record<string, unknown>[];
  /** Log entries of one event name. */
  logNamed(event: string): Record<string, unknown>[];
}

const cleanups: (() => Promise<void>)[] = [];

afterEach(async () => {
  for (const cleanup of cleanups.splice(0)) {
    await cleanup();
  }
});

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  });
}

export function errorResponse(status: number, code: string): Response {
  return json(status, {
    error: { code, message: code, request_id: 'req-collect-1', retryable: false },
  });
}

export function uploadUrlAnswer(input: {
  readonly artifactId?: string;
  readonly bytes: number;
  readonly sensitivity?: string;
  readonly sha256?: string;
}): Record<string, unknown> {
  const artifactId = input.artifactId ?? randomUUID();
  const checksum = Buffer.from(input.sha256?.replace('sha256:', '') ?? '', 'hex').toString(
    'base64',
  );
  return {
    artifact_id: artifactId,
    object_key: `pending/org/${artifactId}`,
    upload_url: `${API_URL}/put/${artifactId}`,
    required_headers: {
      'Content-Length': String(input.bytes),
      'x-amz-checksum-sha256': checksum,
    },
    expires_at: '2031-06-01T12:00:00.000Z',
    ...(input.sensitivity === undefined ? {} : { sensitivity: input.sensitivity }),
  };
}

function defaultResponse(
  call: ServerCall,
  artifacts: Map<string, { readonly bytes: number; readonly sensitivity: string }>,
): Response {
  const url = new URL(call.url);
  if (call.method === 'POST' && url.pathname.endsWith('/artifacts/upload-url')) {
    const body = (call.json ?? {}) as Record<string, unknown>;
    const artifactId = randomUUID();
    const bytes = typeof body['bytes'] === 'number' ? body['bytes'] : 0;
    const sensitivity = body['sensitivity'] === 'sensitive' ? 'sensitive' : 'normal';
    const sha256 = typeof body['sha256'] === 'string' ? body['sha256'] : undefined;
    artifacts.set(artifactId, { bytes, sensitivity });
    return json(
      201,
      uploadUrlAnswer({
        artifactId,
        bytes,
        sensitivity,
        ...(sha256 === undefined ? {} : { sha256 }),
      }),
    );
  }
  if (call.method === 'PUT') {
    return new Response(null, { status: 200 });
  }
  if (call.method === 'POST' && url.pathname.endsWith('/complete')) {
    const parts = url.pathname.split('/');
    const artifactId = parts[parts.length - 2] ?? '';
    const stored = artifacts.get(artifactId);
    return json(200, {
      artifact_id: artifactId,
      state: 'ready',
      bytes: stored?.bytes ?? null,
      scan_state: 'pending',
      failure_code: null,
    });
  }
  return errorResponse(404, 'not_found');
}

/** The upload-url, presigned PUT and complete routes of one server, recorded. */
export function createFakeServer(): FakeServer {
  const calls: ServerCall[] = [];
  const artifacts = new Map<string, { readonly bytes: number; readonly sensitivity: string }>();
  let handler: ServerOverride | undefined;
  const fetchImpl: typeof fetch = async (input, init) => {
    const request = input instanceof Request ? input : new Request(input, init);
    const method = request.method.toUpperCase();
    const raw = request.body === null ? Buffer.alloc(0) : Buffer.from(await request.arrayBuffer());
    const call: ServerCall = {
      method,
      url: request.url,
      json: method !== 'PUT' && raw.length > 0 ? JSON.parse(raw.toString('utf8')) : undefined,
    };
    calls.push(call);
    const overridden = handler?.(call);
    if (overridden !== undefined) {
      return await overridden;
    }
    return defaultResponse(call, artifacts);
  };
  return {
    fetch: fetchImpl,
    calls,
    override(next) {
      handler = next;
    },
  };
}

function planOf(options: CollectOptions): JobPlan {
  return {
    runNamespace: 'run-0123456789abcdef0123456789abcdef',
    sideEffecting: false,
    repo: 'https://git.example.com/org/repo',
    commit: 'b'.repeat(40),
    suiteRevisionId: '0192f0c1-0000-7000-8000-000000000001',
    appDigest: `sha256:${'c'.repeat(64)}`,
    environmentRevisionId: '0192f0c1-0000-7000-8000-000000000002',
    engine: {
      family: 'playwright',
      version: '1.57.0',
      imageDigest: `sha256:${'a'.repeat(64)}`,
    },
    queueTimeoutS: 600,
    executionTimeoutS: 3600,
    limits: { memoryMb: 2048, wallClockS: 3600 },
    secretRefs: [],
    artifactPolicy: {
      allowPaths: options.allowPaths ?? ['test-results'],
      maxBytes: options.maxBytes ?? 4096,
      kinds: options.kinds ?? ['trace', 'screenshot', 'video', 'dom_snapshot'],
      defaultSensitivity: options.defaultSensitivity ?? 'normal',
    },
    operations: [],
  };
}

function claimOf(options: CollectOptions): ClaimedJob {
  return {
    jobId: JOB_ID,
    leaseId: LEASE_ID,
    epoch: 1,
    expiresAt: '2031-06-01T12:00:00.000Z',
    heartbeatMs: 2000,
    spec: {},
    producerId: PRODUCER_ID,
    shard: 0,
    manifestHash: `sha256:${'0'.repeat(64)}`,
    disabledKinds: options.disabledKinds ?? [],
    attemptOffset: options.attemptOffset ?? 0,
  };
}

interface WorldDirs {
  readonly workspaceDirectory: string;
  readonly spoolDirectory: string;
  readonly checkoutDirectory: string;
  readonly requestsDirectory: string;
}

async function makeDirs(root: string): Promise<WorldDirs> {
  const workspaceDirectory = join(root, 'workspace');
  const spoolDirectory = join(root, 'spool');
  const checkoutDirectory = join(workspaceDirectory, 'checkout');
  const requestsDirectory = join(spoolDirectory, attachmentRequestsDirectory);
  await mkdir(checkoutDirectory, { recursive: true, mode: 0o700 });
  await mkdir(spoolDirectory, { recursive: true, mode: 0o700 });
  return { workspaceDirectory, spoolDirectory, checkoutDirectory, requestsDirectory };
}

interface WorldDeps {
  readonly gate: LeaseGate;
  readonly clock: FakeClock;
  readonly log: LogSink;
  readonly bearer: Bearer;
}

function inputFactory(
  dirs: WorldDirs,
  options: CollectOptions,
  deps: WorldDeps,
): (overrides?: Partial<CollectInput>) => CollectInput {
  return (overrides = {}) => ({
    workspaceDirectory: dirs.workspaceDirectory,
    spoolDirectory: dirs.spoolDirectory,
    claim: claimOf(options),
    runId: RUN_ID,
    plan: planOf(options),
    holdsSecrets: options.holdsSecrets ?? false,
    server: { apiUrl: API_URL, bearer: deps.bearer },
    gate: deps.gate,
    clock: deps.clock,
    deadline: options.deadline ?? deps.clock.elapsed() + defaultDeadlineMs,
    log: (event, fields) => deps.log.log(event, fields),
    ...overrides,
  });
}

async function writeRequest(
  requestsDirectory: string,
  file: string,
  overrides: RequestOverrides,
  fileName?: string,
): Promise<string> {
  const placeholderId = overrides.placeholderId ?? randomUUID();
  const record = {
    protocol: 'evidgate.attachment-request.v1',
    placeholderId,
    runId: RUN_ID,
    producerId: PRODUCER_ID,
    executionKey: EXECUTION_KEY,
    attemptNo: 1,
    kind: 'trace' as ArtifactKind,
    mediaType: 'application/zip',
    file,
    ...overrides,
  };
  await mkdir(requestsDirectory, { recursive: true, mode: 0o700 });
  await writeFile(
    join(requestsDirectory, `${fileName ?? placeholderId}.json`),
    JSON.stringify(record),
  );
  return placeholderId;
}

/** Builds one test's workspace, spool, clock, log, gate and fake server; removed afterwards. */
export async function createWorld(options: CollectOptions = {}): Promise<CollectWorld> {
  const root = await mkdtemp(join(tmpdir(), 'evidgate-collect-'));
  const dirs = await makeDirs(root);
  const clock = createFakeClock();
  const log = createLogSink(() => clock.wall());
  const server = createFakeServer();
  const controller = new AbortController();
  const gate = createLeaseGate({ fetch: server.fetch, signal: controller.signal, clock });
  cleanups.push(async () => {
    clock.dispose();
    await rm(root, { recursive: true, force: true });
  });
  const bearer: Bearer = {
    token: () => Promise.resolve(bearerToken),
    refused: () => Promise.resolve(),
  };
  const hostPath = (relative: string): string => join(dirs.checkoutDirectory, relative);
  return {
    root,
    ...dirs,
    log,
    clock,
    server,
    gate,
    controller,
    hostPath,
    input: inputFactory(dirs, options, { gate, clock, log, bearer }),
    async writeCheckout(relative: string, content: string | Uint8Array): Promise<string> {
      const host = hostPath(relative);
      await mkdir(dirname(host), { recursive: true, mode: 0o700 });
      await writeFile(host, content);
      return `/workspace/checkout/${relative}`;
    },
    request: (file, overrides = {}, fileName) =>
      writeRequest(dirs.requestsDirectory, file, overrides, fileName),
    async writeRawRequest(fileName: string, content: string | Uint8Array): Promise<void> {
      await mkdir(dirs.requestsDirectory, { recursive: true, mode: 0o700 });
      await writeFile(join(dirs.requestsDirectory, fileName), content);
    },
    logWithCode: (code) => log.events().filter((entry) => entry['code'] === code),
    logNamed: (event) => log.events().filter((entry) => entry['event'] === event),
  };
}
