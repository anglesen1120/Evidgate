import { createHash } from 'node:crypto';
import { mkdtemp, readdir, readFile, realpath, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import type { Page } from '@playwright/test';
import type { RegisterGeneratedScriptRequest, ScriptStepBindingDto } from '@evidgate/sdk';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { CliError } from '../errors.js';

import { deriveScriptIdentity } from './scriptId.js';
import {
  readGenerationContext,
  runGenerate,
  type GenerateRunDeps,
  type GenerateRunInput,
} from './runGenerate.js';
import type { BoundStep, CaseStep, ExplorationCaps, ExplorationSession } from './types.js';

const orgId = '00000000-0000-7000-8000-000000000009';
const projectId = '00000000-0000-7000-8000-000000000001';
const caseId = '0198a000-0000-7000-8000-000000000002';
const testCaseId = '0198a000-0000-7000-8000-000000000003';
const revisionHash = `sha256:${'a'.repeat(64)}`;
const baseUrl = 'https://staging.example.test';
const caps: ExplorationCaps = { pages: 25, steps: 200, seconds: 120, dom_bytes: 2_097_152 };

const contextSteps: CaseStep[] = [
  { no: 1, action: 'Open the home page', expected: 'The page is shown' },
  { no: 2, action: 'Click Save', expected: 'Saved is announced' },
];

function contextBody(
  overrides: {
    case?: Record<string, unknown>;
    env?: Record<string, unknown>;
    root?: Record<string, unknown>;
  } = {},
): Record<string, unknown> {
  return {
    org_id: orgId,
    manual_case: {
      id: caseId,
      code: 'C-1',
      title: 'Save settings',
      version_no: 3,
      test_case_id: testCaseId,
      steps: contextSteps,
      ...overrides.case,
    },
    environment: {
      key: 'staging',
      base_url: baseUrl,
      revision_hash: revisionHash,
      allowed_origins: [baseUrl],
      ...overrides.env,
    },
    caps,
    ...overrides.root,
  };
}

const boundStep: BoundStep = {
  no: 1,
  title: 'Open the home page',
  state: 'bound',
  operations: [{ op: 'goto', path: '' }],
};

const unboundStep: BoundStep = {
  no: 2,
  title: 'Click Save',
  state: 'unbound',
  reason: 'no_candidate',
  operations: [],
};

function toBinding(step: BoundStep): ScriptStepBindingDto {
  if (step.state === 'bound') {
    return {
      no: step.no,
      binding_state: 'bound',
      source: 'rules',
      locator: { strategy: 'css', value: '#home' },
      pre_action_check: { exists: true, unique: true, visible: true, enabled: true },
    };
  }
  return {
    no: step.no,
    binding_state: step.state,
    source: 'none',
    ...(step.reason === undefined ? {} : { reason: step.reason }),
  };
}

function registeredFor(request: RegisterGeneratedScriptRequest): Record<string, unknown> {
  const newline = request.content.indexOf('\n');
  const body = request.content.slice(newline + 1);
  const identity = deriveScriptIdentity({
    orgId,
    projectId,
    caseId,
    caseVersionNo: 3,
    environmentKey: 'staging',
    environmentRevisionHash: revisionHash,
    body,
  });
  return {
    script_id: identity.scriptId,
    state: 'draft',
    lint_state: 'unavailable',
    content_hash: identity.contentHash,
    version: 1,
  };
}

interface Spies {
  calls: string[];
  contextRequests: unknown[];
  registrations: Array<{ request: RegisterGeneratedScriptRequest; fingerprint: string }>;
  sessionOptions: Array<Record<string, unknown>>;
  closed: number;
  boundReturn: BoundStep[];
  registerAnswer: (request: RegisterGeneratedScriptRequest) => unknown;
  contextAnswer: () => unknown;
  bindError?: Error;
  openError?: Error;
}

function spies(): Spies {
  return {
    calls: [],
    contextRequests: [],
    registrations: [],
    sessionOptions: [],
    closed: 0,
    boundReturn: [boundStep, unboundStep],
    registerAnswer: registeredFor,
    contextAnswer: () => contextBody(),
  };
}

function depsFor(state: Spies): GenerateRunDeps<{ tag: string }> {
  const session: ExplorationSession = {
    page: {} as Page,
    goto: () => Promise.resolve(),
    checkpoint: () => Promise.resolve(),
    takeRefusal: () => false,
    remainingMs: () => 60_000,
    withinDeadline: (work) => work(),
    close: () => {
      state.closed += 1;
      return Promise.resolve();
    },
  };
  return {
    getContext: (request) => {
      state.calls.push('getContext');
      state.contextRequests.push(request);
      try {
        return Promise.resolve(state.contextAnswer());
      } catch (error) {
        return Promise.reject(error instanceof Error ? error : new Error('context refusal'));
      }
    },
    loadPlaywright: (cwd) => {
      state.calls.push(`loadPlaywright:${cwd}`);
      return Promise.resolve({ tag: cwd });
    },
    openExplorationSession: (options) => {
      state.calls.push('openExplorationSession');
      state.sessionOptions.push(options);
      if (state.openError !== undefined) return Promise.reject(state.openError);
      return Promise.resolve(session);
    },
    bindSteps: () => {
      state.calls.push('bindSteps');
      if (state.bindError !== undefined) return Promise.reject(state.bindError);
      return Promise.resolve(state.boundReturn);
    },
    toStepBinding: toBinding,
    register: (request, fingerprint) => {
      state.calls.push('register');
      state.registrations.push({ request, fingerprint });
      try {
        return Promise.resolve(state.registerAnswer(request));
      } catch (error) {
        return Promise.reject(error instanceof Error ? error : new Error('register refusal'));
      }
    },
  };
}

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
    const context = readGenerationContext(body, { caseId, environmentKey: 'staging' });
    expect(context.testCaseId).toBeUndefined();
    expect(context.orgId).toBe(orgId);
    expect(context.steps).toEqual(contextSteps);
  });
});
