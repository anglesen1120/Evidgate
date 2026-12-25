import { HttpHeaders, HttpRequest } from '@angular/common/http';
import type {
  ErrorEnvelope,
  GeneratedScriptDetailDto,
  GeneratedScriptListResponse,
} from '@evidgate/sdk';
import type { FixtureEntry } from './fixture-catalog';
import { scriptSpecOf } from './fixture-generated-scripts-filler';
import { GeneratedScriptsFixtureScenario } from './fixture-generated-scripts';

const BASE = 'http://localhost:3000/v1';
export const PROJECT = '018f0000-0000-7000-8000-00000000a810';
export const SCRIPTS = `/projects/${PROJECT}/generated-scripts`;
export const REQUEST_ID = 'req-s810';

export interface CallOptions {
  readonly variant?: Readonly<Record<string, string>>;
  readonly body?: unknown;
  readonly headers?: Readonly<Record<string, string>>;
}

export interface WriteOptions extends CallOptions {
  readonly hash?: string;
  readonly etag?: string | null;
  readonly key?: string | null;
  readonly reason?: string;
  readonly body?: unknown;
}

export type WriteAction = 'approve' | 'stability-check' | 'activate' | 'retire';

export function call(
  scenario: GeneratedScriptsFixtureScenario,
  method: string,
  path: string,
  options: CallOptions = {},
): FixtureEntry | undefined {
  const request = new HttpRequest(method, BASE + path, options.body ?? null, {
    headers: new HttpHeaders(options.headers ?? {}),
  });
  const relative = path.split('?')[0] ?? path;
  return scenario.entry(request, relative, (operation) => options.variant?.[operation] ?? 'ok');
}

export function entryOf(scenario: GeneratedScriptsFixtureScenario, path: string): FixtureEntry {
  const entry = call(scenario, 'GET', path);
  if (entry === undefined) throw new Error(`no fixture for ${path}`);
  return entry;
}

export function statusOf(entry: FixtureEntry | undefined): number | undefined {
  return entry?.document.status;
}

export function bodyOf<T>(entry: FixtureEntry | undefined): T {
  if (entry === undefined) throw new Error('no fixture entry');
  if (entry.document.status >= 400) {
    throw new Error(`expected a success answer, got ${entry.document.status}`);
  }
  return entry.document.body as T;
}

export function errorOf(entry: FixtureEntry | undefined): ErrorEnvelope['error'] {
  if (entry === undefined) throw new Error('no fixture entry');
  const body: unknown = entry.document.body;
  if (typeof body !== 'object' || body === null || !('error' in body)) {
    throw new Error('the fixture body is not an error envelope');
  }
  return body.error as ErrorEnvelope['error'];
}

export function listResponse(
  scenario: GeneratedScriptsFixtureScenario,
  query = '',
  variant?: string,
): GeneratedScriptListResponse {
  const options: CallOptions =
    variant === undefined ? {} : { variant: { listGeneratedScripts: variant } };
  return bodyOf<GeneratedScriptListResponse>(call(scenario, 'GET', SCRIPTS + query, options));
}

export function detailResponse(
  scenario: GeneratedScriptsFixtureScenario,
  id: string,
): { readonly body: GeneratedScriptDetailDto; readonly etag: string | undefined } {
  const entry = entryOf(scenario, `${SCRIPTS}/${id}`);
  return { body: bodyOf<GeneratedScriptDetailDto>(entry), etag: entry.document.headers['ETag'] };
}

let keySeq = 0;

export function resetWriteKeys(): void {
  keySeq = 0;
}

export function write(
  scenario: GeneratedScriptsFixtureScenario,
  id: string,
  action: WriteAction,
  options: WriteOptions = {},
): FixtureEntry | undefined {
  const spec = scriptSpecOf(id);
  if (spec === undefined) throw new Error('unknown script');
  const headers: Record<string, string> = {};
  if (action === 'approve' || action === 'activate') {
    const etag = options.etag === undefined ? '"1"' : options.etag;
    if (etag !== null) headers['If-Match'] = etag;
  }
  const key = options.key === undefined ? `key-${++keySeq}` : options.key;
  if (key !== null) headers['Idempotency-Key'] = key;
  const body =
    options.body ??
    (action === 'approve'
      ? { content_hash: options.hash ?? spec.contentHash }
      : action === 'retire'
        ? { reason: options.reason ?? 'superseded' }
        : {});
  return call(scenario, 'POST', `${SCRIPTS}/${id}/${action}`, {
    ...(options.variant === undefined ? {} : { variant: options.variant }),
    body,
    headers: { ...headers, ...(options.headers ?? {}) },
  });
}
