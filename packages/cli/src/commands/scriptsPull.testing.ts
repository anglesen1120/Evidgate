// The stubbed API and runner the `scripts pull` specs share.
import { contentHashOf } from '@evidgate/healing-validator/script-text';

import { main } from '../main.js';

import {
  capture,
  jsonResponse,
  stubFetch,
  type StubCall,
  type StubHarness,
} from './cliSpec.testing.js';

export const project = '00000000-0000-7000-8000-000000000001';
export const apiToken = ['evg', 'test', 'pull', 'token'].join('_');
export const other = '0198a000-0000-7000-8000-000000000099';

export function idAt(index: number): string {
  return `0198a000-0000-7000-8000-${String(index).padStart(12, '0')}`;
}

export function makeScript(scriptId: string, body = 'it("saves", () => {});\n') {
  const content = `// evidgate.script: ${scriptId}\n${body}`;
  return { scriptId, content, contentHash: contentHashOf(content) };
}

export interface ScriptEntry {
  readonly scriptId: string;
  readonly content: string;
  readonly contentHash: string;
  readonly state?: string;
  readonly revision?: 'approved' | 'none';
}

export interface FakeApi {
  readonly entries: ScriptEntry[];
  readonly pageLimit: number;
  readonly serverRevision: (scriptId: string) => Response | undefined;
  readonly cursorRepeat: boolean;
  readonly onRequest?: (call: StubCall) => void;
}

export function fakeApi(api: FakeApi): StubHarness {
  return stubFetch((call) => {
    api.onRequest?.(call);
    const url = new URL(call.url);
    if (url.pathname === `/v1/projects/${project}/generated-scripts`) {
      if (api.cursorRepeat) {
        return jsonResponse(200, { items: [], next_cursor: 'same' });
      }
      const cursor = url.searchParams.get('cursor');
      const start = cursor === null ? 0 : Number(cursor);
      const page = api.entries.slice(start, start + api.pageLimit).map((entry) => ({
        script_id: entry.scriptId,
        state: entry.state ?? 'active',
        revision_state: entry.revision ?? 'approved',
      }));
      const next =
        start + api.pageLimit < api.entries.length ? String(start + api.pageLimit) : undefined;
      return jsonResponse(200, {
        items: page,
        ...(next === undefined ? {} : { next_cursor: next }),
      });
    }
    const match = /^\/v1\/projects\/[^/]+\/generated-scripts\/([^/]+)\/revision$/.exec(
      url.pathname,
    );
    const scriptId = match?.[1];
    if (scriptId !== undefined) {
      const override = api.serverRevision(scriptId);
      if (override !== undefined) return override;
      const entry = api.entries.find((candidate) => candidate.scriptId === scriptId);
      if (entry === undefined) {
        return jsonResponse(404, {
          error: { code: 'not_found', message: 'no script', request_id: 'r1', retryable: false },
        });
      }
      return jsonResponse(200, {
        content_hash: entry.contentHash,
        approved_at: '2026-12-20T00:00:00Z',
        content: entry.content,
      });
    }
    return jsonResponse(500, {});
  });
}

export function env(origin: string): Record<string, string> {
  return { EVIDGATE_API_URL: origin, EVIDGATE_PROJECT: project, EVIDGATE_API_TOKEN: apiToken };
}

export async function runPull(
  stub: StubHarness,
  dir: string,
  extra: string[] = [],
): Promise<{ code: number; stdout: string; stderr: string }> {
  const out = capture();
  const code = await main(
    ['scripts', 'pull', '--out', dir, ...extra],
    env('http://127.0.0.1:9'),
    out.io,
    { fetch: stub.fetchImpl, sleep: () => Promise.resolve(), random: () => 0 },
  );
  return { code, stdout: out.stdout.join(''), stderr: out.stderr.join('') };
}
