// `evidgate generate` on the real command registry: flag and token refusals before any
// request, the context refusal shape, the `--json` member set and the register call with its
// `Idempotency-Key` and single attempt.
import { mkdtemp, readdir, readFile, realpath, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { startFixtureApp, type FixtureApp } from '../generate/fixtureApp.testing.js';
import { main } from '../main.js';
import { resetSecrets } from '../redact.js';

import { capture, jsonResponse, stubFetch } from './cliSpec.testing.js';

import type * as Emitter from '../generate/emitter.js';

// Lets one test stand in for a faulty emitter; every other test runs the real one.
const overrides = vi.hoisted((): { emit?: (() => string) | undefined } => ({}));
vi.mock('../generate/emitter.js', async (importOriginal) => {
  const real = await importOriginal<typeof Emitter>();
  return {
    ...real,
    emitScriptBody: (input: Emitter.EmitInput) => overrides.emit?.() ?? real.emitScriptBody(input),
  };
});

const project = '00000000-0000-7000-8000-000000000001';
const orgId = '00000000-0000-7000-8000-000000000009';
const caseId = '0198a000-0000-7000-8000-000000000002';
const linkedCaseId = '0198a000-0000-7000-8000-000000000003';
const annotationId = '0198a000-0000-7000-8000-000000000004';
const revisionHash = `sha256:${'a'.repeat(64)}`;
const apiToken = 'evg_test_project_token_value';

const pageHtml = `<!doctype html>
<html lang="en">
  <head><title>Fixture</title></head>
  <body>
    <h1>Settings</h1>
    <label for="name">Display name</label>
    <input id="name" data-testid="name-input" />
    <button id="save" type="button"
      onclick="document.getElementById('status').textContent = 'Saved ' + document.getElementById('name').value">Save</button>
    <p id="status" role="status"></p>
  </body>
</html>`;

function baseEnv(origin: string): Record<string, string> {
  return {
    EVIDGATE_API_URL: origin,
    EVIDGATE_PROJECT: project,
    EVIDGATE_API_TOKEN: apiToken,
  };
}

function contextBody(
  origin: string,
  steps: Array<Record<string, unknown>>,
): Record<string, unknown> {
  return {
    org_id: orgId,
    manual_case: {
      id: caseId,
      code: 'C-1',
      title: 'Save settings',
      version_no: 3,
      test_case_id: linkedCaseId,
      annotation_id: annotationId,
      steps,
    },
    environment: {
      key: 'staging',
      base_url: origin,
      revision_hash: revisionHash,
      allowed_origins: [origin],
    },
    caps: { pages: 25, steps: 200, seconds: 120, dom_bytes: 2_097_152 },
  };
}

function scriptIdFromContent(content: string): string {
  return content.slice('// evidgate.script: '.length, content.indexOf('\n'));
}

function registered(
  content: string,
  contentHash: string,
  overrides: Record<string, unknown> = {},
): Response {
  return jsonResponse(201, {
    script_id: scriptIdFromContent(content),
    state: 'draft',
    lint_state: 'unavailable',
    content_hash: contentHash,
    version: 1,
    ...overrides,
  });
}

describe('generate command', () => {
  let outDir: string;
  let app: FixtureApp;

  beforeEach(async () => {
    resetSecrets();
    outDir = await mkdtemp(join(tmpdir(), 'evidgate-generate-cli-'));
    app = await startFixtureApp({ '/': pageHtml });
  });

  afterEach(async () => {
    delete overrides.emit;
    await app.close();
    await rm(outDir, { recursive: true, force: true });
  });

  function argv(extra: string[] = []): string[] {
    return ['generate', '--case', caseId, '--env', 'staging', '--out', outDir, ...extra];
  }

  it('refuses a missing project API token before any request', async () => {
    const stub = stubFetch(() => jsonResponse(500, {}));
    const out = capture();
    const env = { EVIDGATE_API_URL: app.origin, EVIDGATE_PROJECT: project };
    expect(await main(argv(), env, out.io, { fetch: stub.fetchImpl })).toBe(3);
    expect(stub.calls).toEqual([]);
    expect(out.stdout.join('')).toBe('');
    expect(out.stderr.join('')).toBe(
      'evidgate: error missing_config: missing configuration: EVIDGATE_API_TOKEN\n',
    );
  });

  it('refuses bad flags as usage before the token or the network', async () => {
    const stub = stubFetch(() => jsonResponse(500, {}));
    const env = baseEnv(app.origin);
    const cases: string[][] = [
      ['generate', '--case', 'not-a-uuid', '--env', 'staging', '--out', outDir],
      ['generate', '--case', caseId, '--env', 'Bad Key', '--out', outDir],
      ['generate', '--case', caseId, '--env', 'staging'],
      ['generate', '--case', caseId, '--case', caseId, '--env', 'staging', '--out', outDir],
      ['generate', '--case', caseId, '--env', 'staging', '--out', outDir, '--seed', ''],
    ];
    for (const line of cases) {
      const out = capture();
      expect(await main(line, env, out.io, { fetch: stub.fetchImpl }), line.join(' ')).toBe(3);
      expect(out.stderr.join(''), line.join(' ')).toContain('evidgate: error usage:');
    }
    expect(stub.calls).toEqual([]);
    expect(await readdir(outDir)).toEqual([]);
  });

  it('refuses a project that is not a UUID before any request', async () => {
    const stub = stubFetch(() => jsonResponse(500, {}));
    const out = capture();
    const env = { ...baseEnv(app.origin), EVIDGATE_PROJECT: 'proj-1' };
    expect(await main(argv(), env, out.io, { fetch: stub.fetchImpl })).toBe(3);
    expect(stub.calls).toEqual([]);
    expect(out.stderr.join('')).toContain('evidgate: error usage:');
  });

  it('sends the project token to the context route and reports a server refusal with its details', async () => {
    const stub = stubFetch((call) => {
      expect(call.url).toBe(`${app.origin}/v1/projects/${project}/generated-scripts/context`);
      expect(call.headers.get('authorization')).toBe(`Bearer ${apiToken}`);
      expect(call.json).toEqual({ manual_test_case_id: caseId, environment_key: 'staging' });
      return jsonResponse(422, {
        error: {
          code: 'request_invalid',
          message: 'the case is not approved',
          request_id: 'req-1',
          retryable: false,
          details: [{ index: 0, path: '/case', reason: 'case_not_approved' }],
        },
      });
    });
    const out = capture();
    expect(await main(argv(), baseEnv(app.origin), out.io, { fetch: stub.fetchImpl })).toBe(3);
    expect(stub.calls).toHaveLength(1);
    expect(out.stdout.join('')).toBe('');
    expect(out.stderr.join('')).toContain('evidgate: error request_invalid:');
    expect(out.stderr.join('')).toContain(
      'evidgate: detail: index=0 path=/case reason=case_not_approved',
    );
    expect(await readdir(outDir)).toEqual([]);
  });

  it('exits 3 without writing or registering a script that fails lint, printing ids only', async () => {
    const stub = stubFetch(() =>
      jsonResponse(200, contextBody(app.origin, [{ no: 1, action: 'Click Save', expected: 'ok' }])),
    );
    overrides.emit = () => 'test.skip("secret-title-sentinel", async () => {});\n';
    const out = capture();

    expect(await main(argv(), baseEnv(app.origin), out.io, { fetch: stub.fetchImpl })).toBe(3);

    expect(stub.calls.map((call) => call.url)).toEqual([
      `${app.origin}/v1/projects/${project}/generated-scripts/context`,
    ]);
    expect(await readdir(outDir)).toEqual([]);
    expect(out.stdout.join('')).toBe('');
    const stderr = out.stderr.join('');
    expect(stderr).toContain('evidgate: error locator_policy_violation:');
    expect(stderr).toContain('rule=skip_fixme reason=skip_fixme_injected line=2 column=1');
    expect(stderr).not.toContain('sentinel');
  }, 60_000);

  it('keeps a 401 server code as the error code', async () => {
    const stub = stubFetch(() =>
      jsonResponse(401, {
        error: {
          code: 'token_invalid',
          message: 'unknown token',
          request_id: 'req-2',
          retryable: false,
          details: [],
        },
      }),
    );
    const out = capture();
    expect(await main(argv(), baseEnv(app.origin), out.io, { fetch: stub.fetchImpl })).toBe(3);
    expect(out.stderr.join('')).toContain('evidgate: error token_invalid:');
    expect(stub.calls).toHaveLength(1);
  });

  it('registers once with the fingerprint key and prints only ids, counts and the file path', async () => {
    const steps = [{ no: 1, action: 'Click Save', expected: 'Saved' }];
    let registeredRequest: unknown;
    let registerKey: string | null = null;
    let registerCalls = 0;
    const stub = stubFetch((call) => {
      if (call.url.endsWith('/generated-scripts/context')) {
        return jsonResponse(200, contextBody(app.origin, steps));
      }
      registerCalls += 1;
      registerKey = call.key;
      registeredRequest = call.json;
      const body = call.json as { content: string; content_hash: string };
      return registered(body.content, body.content_hash);
    });
    const out = capture();
    const code = await main(argv(['--json']), baseEnv(app.origin), out.io, {
      fetch: stub.fetchImpl,
    });
    expect(code, out.stderr.join('')).toBe(0);
    expect(stub.calls).toHaveLength(2);
    expect(registerCalls).toBe(1);
    expect(registerKey).toMatch(/^[0-9a-f]{64}$/);
    expect(stub.calls[1]?.url).toBe(`${app.origin}/v1/projects/${project}/generated-scripts`);
    const request = registeredRequest as {
      content: string;
      content_hash: string;
      steps: Array<Record<string, unknown>>;
    };
    expect(request.steps).toHaveLength(1);
    expect(request.steps[0]?.['no']).toBe(1);
    expect(typeof request.steps[0]?.['binding_state']).toBe('string');
    expect(out.stderr.join('')).toBe('');

    const lines = out.stdout.join('').trimEnd().split('\n');
    expect(lines).toHaveLength(1);
    const summary = JSON.parse(lines[0] ?? '') as Record<string, unknown>;
    expect(Object.keys(summary)).toEqual([
      'script_id',
      'state',
      'content_hash',
      'file',
      'bound',
      'unbound',
      'not_applicable',
      'evidence',
    ]);
    expect(summary['state']).toBe('draft');
    expect(summary['content_hash']).toBe(request.content_hash);
    expect(summary['file']).toBe(
      join(await realpath(outDir), `${String(summary['script_id'])}.spec.ts`),
    );
    expect(
      (summary['bound'] as number) +
        (summary['unbound'] as number) +
        (summary['not_applicable'] as number),
    ).toBe(1);
    // Nothing from the case or page appears in the output or the file name.
    const stdout = out.stdout.join('');
    expect(stdout).not.toContain('Click Save');
    expect(stdout).not.toContain('Saved');
    expect(stdout).not.toContain(apiToken);
    expect(stdout).not.toContain('/generated-scripts');
    const files = await readdir(outDir);
    expect(files).toEqual([`${String(summary['script_id'])}.spec.ts`]);
    const content = await readFile(join(outDir, files[0] ?? ''), 'utf8');
    expect(content.startsWith(`// evidgate.script: ${String(summary['script_id'])}\n`)).toBe(true);
    expect(content).toContain(`"evidgate.id", description: "${annotationId}"`);
    expect(content).not.toContain(linkedCaseId);
  }, 60_000);

  it('exits 0 and registers the draft when a step cannot be bound', async () => {
    const steps = [{ no: 1, action: 'Click the Nowhere button', expected: '' }];
    const stub = stubFetch((call) => {
      if (call.url.endsWith('/generated-scripts/context')) {
        return jsonResponse(200, contextBody(app.origin, steps));
      }
      const body = call.json as { content: string; content_hash: string };
      return registered(body.content, body.content_hash);
    });
    const out = capture();
    const code = await main(argv(['--json']), baseEnv(app.origin), out.io, {
      fetch: stub.fetchImpl,
    });
    expect(code, out.stderr.join('')).toBe(0);
    const summary = JSON.parse(out.stdout.join('')) as Record<string, unknown>;
    expect(summary).toMatchObject({ state: 'draft', bound: 0, unbound: 1 });
    expect(stub.calls).toHaveLength(2);
  }, 60_000);

  it('keeps the file and exits 3 with the server code when registration fails, with one POST', async () => {
    const steps = [{ no: 1, action: 'Click Save', expected: 'Saved' }];
    const stub = stubFetch((call) => {
      if (call.url.endsWith('/generated-scripts/context')) {
        return jsonResponse(200, contextBody(app.origin, steps));
      }
      return jsonResponse(409, {
        error: {
          code: 'idempotency_conflict',
          message: 'same key, different body',
          request_id: 'req-3',
          retryable: false,
          details: [],
        },
      });
    });
    const out = capture();
    const code = await main(argv(), baseEnv(app.origin), out.io, { fetch: stub.fetchImpl });
    expect(code).toBe(3);
    expect(stub.calls).toHaveLength(2);
    expect(out.stdout.join('')).toBe('');
    expect(out.stderr.join('')).toContain('evidgate: error idempotency_conflict:');
    const files = await readdir(outDir);
    expect(files).toHaveLength(1);
    expect(files[0]).toMatch(
      /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\.spec\.ts$/,
    );
    const content = await readFile(join(outDir, files[0] ?? ''), 'utf8');
    expect(content).toContain(`// evidgate.script: ${files[0]?.replace('.spec.ts', '')}`);
  }, 60_000);

  it('reports zero evidence counts for a context that carries no capture object', async () => {
    const steps = [{ no: 1, action: 'Click Save', expected: 'Saved' }];
    const stub = stubFetch((call) => {
      if (call.url.endsWith('/generated-scripts/context')) {
        return jsonResponse(200, contextBody(app.origin, steps));
      }
      const body = call.json as { content: string; content_hash: string };
      return registered(body.content, body.content_hash);
    });
    const out = capture();
    const code = await main(argv(), baseEnv(app.origin), out.io, { fetch: stub.fetchImpl });
    expect(code, out.stderr.join('')).toBe(0);
    const stdout = out.stdout.join('');
    expect(stdout).toContain('\nevidence stored=0 skipped=0 failed=0\n');
    expect(stub.calls).toHaveLength(2);
  }, 60_000);

  it('keeps the registered script and exit 0 when the evidence is refused', async () => {
    const steps = [{ no: 1, action: 'Click the Save button', expected: '' }];
    const stub = stubFetch((call) => {
      if (call.url.endsWith('/generated-scripts/context')) {
        return jsonResponse(200, {
          ...contextBody(app.origin, steps),
          capture: { a11y_snapshot: true, screenshot: false, max_files: 20, max_screenshots: 10 },
        });
      }
      if (call.url.endsWith('/artifacts/upload-url')) {
        const error = { code: 'quota_exceeded', message: 'SERVER-canary', request_id: 'r1' };
        return jsonResponse(429, { error: { ...error, retryable: false } });
      }
      const body = call.json as { content: string; content_hash: string };
      return registered(body.content, body.content_hash);
    });
    const out = capture();
    const code = await main(argv(), baseEnv(app.origin), out.io, { fetch: stub.fetchImpl });
    expect(code, out.stderr.join('')).toBe(0);
    const stdout = out.stdout.join('');
    expect(stdout).toContain('\nevidence stored=0 skipped=1 failed=0 reasons=quota_exceeded:1\n');
    expect(stdout).not.toContain('canary');
    expect(await readdir(outDir)).toHaveLength(1);
    expect(stub.calls).toHaveLength(3);
  }, 60_000);
});
