import { createHash } from 'node:crypto';
import { mkdtemp, readdir, readFile, realpath, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { CliError } from '../errors.js';

import { readGenerationContext, runGenerate, type GenerateRunInput } from './runGenerate.js';
import {
  contextSteps,
  orgId,
  projectId,
  caseId,
  revisionHash,
  baseUrl,
  caps,
  contextBody,
  boundStep,
  unboundStep,
  registeredFor,
  spies,
  depsFor,
} from './runGenerate.testing.js';

describe('runGenerate', () => {
  let outDir: string;

  beforeEach(async () => {
    outDir = await mkdtemp(join(tmpdir(), 'evidgate-generate-run-'));
  });

  afterEach(async () => {
    await rm(outDir, { recursive: true, force: true });
  });

  function input(overrides: Partial<GenerateRunInput> = {}): GenerateRunInput {
    return { projectId, caseId, environmentKey: 'staging', outDir, cwd: '/work', ...overrides };
  }

  it('resolves the context before the browser, writes the file and registers once with the fingerprint key', async () => {
    const state = spies();
    const result = await runGenerate(input({ seedPath: '/seed/login.ts' }), depsFor(state));

    expect(state.calls).toEqual([
      'getContext',
      'loadPlaywright:/work',
      'openExplorationSession',
      'bindSteps',
      'register',
    ]);
    expect(state.contextRequests).toEqual([
      { manual_test_case_id: caseId, environment_key: 'staging' },
    ]);
    expect(state.sessionOptions[0]).toMatchObject({
      playwright: { tag: '/work' },
      baseUrl: `${baseUrl}/`,
      allowedOrigins: [baseUrl],
      caps,
      seedPath: '/seed/login.ts',
    });
    expect(state.closed).toBe(1);
    expect(state.registrations).toHaveLength(1);
    const { request, fingerprint } = state.registrations[0]!;
    expect(fingerprint).toMatch(/^[0-9a-f]{64}$/);
    expect(request.manual_test_case_id).toBe(caseId);
    expect(request.manual_test_case_version_no).toBe(3);
    expect(request.environment_key).toBe('staging');
    expect(request.environment_revision_hash).toBe(revisionHash);
    expect(request.lint_state).toBe('passed');
    expect(request.steps).toHaveLength(2);
    expect(request.steps[0]?.binding_state).toBe('bound');
    expect(request.steps[1]).toMatchObject({ binding_state: 'unbound', reason: 'no_candidate' });

    const content = await readFile(join(outDir, `${result.scriptId}.spec.ts`), 'utf8');
    expect(result.file).toBe(join(await realpath(outDir), `${result.scriptId}.spec.ts`));
    expect(content).toBe(request.content);
    expect(content.split('\n')[0]).toBe(`// evidgate.script: ${result.scriptId}`);
    expect(content).toContain(`test.use({ baseURL: "${baseUrl}/" });`);
    expect(content).toContain('evidgate: step 2 is unbound (no_candidate)');
    expect(request.content_hash).toBe(
      `sha256:${createHash('sha256').update(content, 'utf8').digest('hex')}`,
    );
    expect(result).toMatchObject({
      state: 'draft',
      contentHash: request.content_hash,
      bound: 1,
      unbound: 1,
      notApplicable: 0,
    });
  });

  it('opens no browser when route 1 refuses the context', async () => {
    const state = spies();
    const refusal = new CliError('the case is not approved', {
      code: 'request_failed',
      details: ['index=0 path=/case reason=case_not_approved'],
    });
    state.contextAnswer = () => {
      throw refusal;
    };
    await expect(runGenerate(input(), depsFor(state))).rejects.toBe(refusal);
    expect(state.calls).toEqual(['getContext']);
    expect(await readdir(outDir)).toEqual([]);
  });

  it('refuses a malformed context body with request_failed before any browser starts', async () => {
    const mutations: Array<[string, Record<string, unknown>]> = [
      ['missing org_id', contextBody({ root: { org_id: undefined } })],
      ['other case id', contextBody({ case: { id: '0198a000-0000-7000-8000-0000000000ff' } })],
      ['no steps', contextBody({ case: { steps: [] } })],
      [
        'bad step number',
        contextBody({ case: { steps: [{ no: 0, action: 'a', expected: 'b' }] } }),
      ],
      ['bad link id', contextBody({ case: { test_case_id: 'not-a-uuid' } })],
      ['link without annotation id', contextBody({ case: { annotation_id: null } })],
      ['annotation id without link', contextBody({ case: { test_case_id: null } })],
      ['bad annotation id', contextBody({ case: { annotation_id: 'not-a-uuid' } })],
      ['other environment key', contextBody({ env: { key: 'prod' } })],
      ['bad revision hash', contextBody({ env: { revision_hash: 'sha256:abc' } })],
      [
        'base url outside origins',
        contextBody({ env: { allowed_origins: ['https://other.example.test'] } }),
      ],
      ['origin with a path', contextBody({ env: { allowed_origins: [`${baseUrl}/app`] } })],
      ['zero caps', contextBody({ root: { caps: { ...caps, pages: 0 } } })],
    ];
    for (const [label, body] of mutations) {
      const state = spies();
      state.contextAnswer = () => body;
      let caught: unknown;
      try {
        await runGenerate(input(), depsFor(state));
      } catch (error) {
        caught = error;
      }
      expect(caught, label).toBeInstanceOf(CliError);
      expect((caught as CliError).code, label).toBe('request_failed');
      expect(state.calls, label).toEqual(['getContext']);
    }
  });

  it('surfaces a seed refusal from the session and registers nothing', async () => {
    const state = spies();
    state.openError = new CliError('the seed file cannot be read', { code: 'seed_unreadable' });
    await expect(
      runGenerate(input({ seedPath: '/missing.ts' }), depsFor(state)),
    ).rejects.toMatchObject({ code: 'seed_unreadable' });
    expect(state.calls).toEqual(['getContext', 'loadPlaywright:/work', 'openExplorationSession']);
    expect(await readdir(outDir)).toEqual([]);
  });

  it('closes the session and writes nothing when binding throws or returns the wrong count', async () => {
    const throwing = spies();
    throwing.bindError = new CliError('navigation left the approved origins', {
      code: 'origin_not_allowed',
    });
    await expect(runGenerate(input(), depsFor(throwing))).rejects.toMatchObject({
      code: 'origin_not_allowed',
    });
    expect(throwing.closed).toBe(1);
    expect(throwing.calls).toEqual([
      'getContext',
      'loadPlaywright:/work',
      'openExplorationSession',
      'bindSteps',
    ]);
    expect(await readdir(outDir)).toEqual([]);

    const short = spies();
    short.boundReturn = [boundStep];
    await expect(runGenerate(input(), depsFor(short))).rejects.toMatchObject({
      code: 'exploration_failed',
    });
    expect(short.closed).toBe(1);
    expect(short.registrations).toEqual([]);
    expect(await readdir(outDir)).toEqual([]);
  });

  it('keeps the written file when registration fails and never retries', async () => {
    const state = spies();
    state.registerAnswer = () => {
      throw new CliError('the server refused the upload', { code: 'idempotency_conflict' });
    };
    await expect(runGenerate(input(), depsFor(state))).rejects.toMatchObject({
      code: 'idempotency_conflict',
    });
    expect(state.calls.filter((call) => call === 'register')).toHaveLength(1);
    const files = await readdir(outDir);
    expect(files).toHaveLength(1);
    expect(files[0]).toMatch(/^[0-9a-f-]{36}\.spec\.ts$/);
    const content = await readFile(join(outDir, files[0] ?? ''), 'utf8');
    expect(content.split('\n')[0]).toBe(`// evidgate.script: ${files[0]?.replace('.spec.ts', '')}`);
    expect(content).toContain('evidgate: step 2 is unbound (no_candidate)');
  });

  it('refuses a register answer that does not match the emitted script', async () => {
    const mismatches: Array<Record<string, unknown>> = [
      { script_id: '713233ce-1ddb-82e0-a9ec-1ddd1af577f2' },
      { content_hash: `sha256:${'b'.repeat(64)}` },
      { state: 'unknown' },
    ];
    for (const mismatch of mismatches) {
      const state = spies();
      state.registerAnswer = (request) => ({ ...registeredFor(request), ...mismatch });
      await expect(runGenerate(input(), depsFor(state))).rejects.toMatchObject({
        code: 'request_failed',
      });
      expect(await readdir(outDir)).toHaveLength(1);
      await rm(join(outDir, (await readdir(outDir))[0] ?? ''));
    }
  });

  it('masks secret-shaped path and query parts of the case title in the script', async () => {
    const state = spies();
    const token = `ghp_${'0123456789abcdef'.repeat(3).slice(0, 36)}`;
    state.contextAnswer = () =>
      contextBody({
        case: { title: `Reset /reset?key=hunter2 and /reset/${token} for ${token}` },
      });
    const result = await runGenerate(input(), depsFor(state));
    const content = await readFile(join(outDir, `${result.scriptId}.spec.ts`), 'utf8');
    expect(content).toContain(
      'test("Reset /reset?key=[redacted] and /reset/[redacted] for [redacted]"',
    );
    expect(content).not.toContain('hunter2');
    expect(content).not.toContain(token);
    expect(state.registrations[0]?.request.content).not.toContain('hunter2');
  });

  it('reports not_applicable steps and writes them without a throw', async () => {
    const state = spies();
    state.boundReturn = [
      {
        no: 1,
        title: 'Open only',
        state: 'not_applicable',
        reason: 'navigation_only',
        operations: [],
      },
      unboundStep,
    ];
    await expect(runGenerate(input(), depsFor(state))).resolves.toMatchObject({
      bound: 0,
      unbound: 1,
      notApplicable: 1,
    });
    expect(state.registrations).toHaveLength(1);
  });
});

describe('readGenerationContext', () => {
  it('rejects a non-object body and accepts a minimal valid one without a linked case', () => {
    expect(() => readGenerationContext(null, { caseId, environmentKey: 'staging' })).toThrowError(
      expect.objectContaining({ code: 'request_failed' }),
    );
    const body = contextBody();
    const manualCase = body['manual_case'] as Record<string, unknown>;
    delete manualCase['test_case_id'];
    delete manualCase['annotation_id'];
    const context = readGenerationContext(body, { caseId, environmentKey: 'staging' });
    expect(context.annotationId).toBeUndefined();
    expect(context.orgId).toBe(orgId);
    expect(context.steps).toEqual(contextSteps);
  });
});
