// The server context, the two bound steps and the recording dependencies the run tests share.
import { deriveScriptIdentity } from './scriptId.js';

import type { CaptureOutcome } from './captureTypes.js';

import type { GenerateRunDeps } from './runGenerate.js';
import type { BoundStep, CaseStep, ExplorationCaps, ExplorationSession } from './types.js';
import type { Page } from '@playwright/test';
import type { RegisterGeneratedScriptRequest, ScriptStepBindingDto } from '@evidgate/sdk';

export const orgId = '00000000-0000-7000-8000-000000000009';
export const projectId = '00000000-0000-7000-8000-000000000001';
export const caseId = '0198a000-0000-7000-8000-000000000002';
export const testCaseId = '0198a000-0000-7000-8000-000000000003';
export const annotationId = '0198a000-0000-7000-8000-000000000004';
export const revisionHash = `sha256:${'a'.repeat(64)}`;
export const baseUrl = 'https://staging.example.test';
export const caps: ExplorationCaps = { pages: 25, steps: 200, seconds: 120, dom_bytes: 2_097_152 };

export const contextSteps: CaseStep[] = [
  { no: 1, action: 'Open the home page', expected: 'The page is shown' },
  { no: 2, action: 'Click Save', expected: 'Saved is announced' },
];

export function contextBody(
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
      annotation_id: annotationId,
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

export const boundStep: BoundStep = {
  no: 1,
  title: 'Open the home page',
  state: 'bound',
  operations: [{ op: 'goto', path: '' }],
};

export const unboundStep: BoundStep = {
  no: 2,
  title: 'Click Save',
  state: 'unbound',
  reason: 'no_candidate',
  operations: [],
};

export function toBinding(step: BoundStep): ScriptStepBindingDto {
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

export function registeredFor(request: RegisterGeneratedScriptRequest): Record<string, unknown> {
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

export interface Spies {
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
  uploads: Array<{ scriptId: string; captured: CaptureOutcome; maxFiles: number }>;
}

export function spies(): Spies {
  return {
    calls: [],
    contextRequests: [],
    registrations: [],
    sessionOptions: [],
    closed: 0,
    boundReturn: [boundStep, unboundStep],
    registerAnswer: registeredFor,
    contextAnswer: () => contextBody(),
    uploads: [],
  };
}

export function depsFor(state: Spies): GenerateRunDeps<{ tag: string }> {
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
    uploadEvidence: (scriptId, captured, maxFiles) => {
      state.calls.push('uploadEvidence');
      state.uploads.push({ scriptId, captured, maxFiles });
      return Promise.resolve({ stored: captured.files.length, skipped: 0, failed: 0, reasons: {} });
    },
  };
}
