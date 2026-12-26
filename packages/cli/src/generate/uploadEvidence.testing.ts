// A client and a store that record every call an evidence upload makes, on a clock that only
// the retry waits move.
import { createApiClient } from '../client.js';
import type { EvidenceTarget } from './uploadEvidence.js';

export const projectId = '00000000-0000-7000-8000-000000000001';
export const scriptId = '0198a000-0000-7000-8000-000000000010';
export const artifactId = '0198a000-0000-7000-8000-000000000020';
const storeUrl = 'https://store.example.test/put?signature=SIGNATURE-canary';

export interface Call {
  readonly method: string;
  readonly path: string;
  readonly headers: Headers;
  readonly body: Buffer;
}

interface Stage {
  mint?: (index: number) => Response | undefined;
  put?: (index: number) => Response;
  complete?: () => Response;
}

interface Harness {
  readonly target: EvidenceTarget;
  readonly calls: Call[];
  clock: number;
}

export function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  });
}

export function refusal(status: number, code: string): Response {
  return json(status, {
    error: { code, message: 'SERVER-canary', request_id: 'r1', retryable: status !== 422 },
  });
}

function minted(body: { bytes: number; sha256: string }): Response {
  const checksum = Buffer.from(body.sha256.slice('sha256:'.length), 'hex').toString('base64');
  return json(201, {
    artifact_id: artifactId,
    object_key: 'pending/o/a',
    upload_url: storeUrl,
    required_headers: {
      'content-length': String(body.bytes),
      'x-amz-checksum-sha256': checksum,
    },
    expires_at: '2030-01-01T00:00:00Z',
  });
}

export function harness(stage: Stage = {}): Harness {
  const calls: Call[] = [];
  let mints = 0;
  let puts = 0;
  const state = { clock: 0 };
  const fetchImpl: typeof fetch = async (input, init) => {
    const request = new Request(input, init?.method === 'PUT' ? { ...init, body: null } : init);
    const url = new URL(request.url);
    const body =
      init?.method === 'PUT'
        ? Buffer.from(init.body as Uint8Array)
        : Buffer.from(await request.arrayBuffer());
    calls.push({ method: request.method, path: url.pathname, headers: request.headers, body });
    if (request.method === 'PUT') return stage.put?.(puts++) ?? new Response(null, { status: 200 });
    if (url.pathname.endsWith('/upload-url')) {
      return stage.mint?.(mints++) ?? minted(JSON.parse(body.toString('utf8')) as never);
    }
    return (
      stage.complete?.() ??
      json(200, {
        artifact_id: artifactId,
        state: 'ready',
        bytes: 1,
        scan_state: 'pending',
        failure_code: null,
      })
    );
  };
  const target: EvidenceTarget = {
    client: createApiClient({ apiUrl: 'https://api.example.test' }, 'token', fetchImpl),
    projectId,
    scriptId,
    deps: {
      fetch: fetchImpl,
      sleep: (milliseconds) => {
        state.clock += milliseconds;
        return Promise.resolve();
      },
      now: () => state.clock,
      random: () => 1,
    },
  };
  return Object.assign(state, { target, calls });
}
