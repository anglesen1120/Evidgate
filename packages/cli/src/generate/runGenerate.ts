// One `evidgate generate` run, with every side effect injected so tests can drive it without
// a browser, a network or a real directory. Order is fixed: the server resolves the case,
// environment and caps BEFORE any browser starts; a refused context therefore opens nothing.
// The exact bytes to be written are linted first: a refused script is neither written nor
// registered. The file is written before registration, so a failed register leaves the file
// and surfaces the server's error code; registration is never retried here or by the caller.
import type { LintResult } from '@evidgate/healing-validator';
import type { RegisterGeneratedScriptRequest, ScriptStepBindingDto } from '@evidgate/sdk';

import { CliError } from '../errors.js';

import { fileLimit, openCapture, type StepCapture } from './capture.js';
import type { CaptureAllowance, CaptureOutcome } from './captureTypes.js';

import { emitScriptBody } from './emitter.js';
import { deriveScriptIdentity } from './scriptId.js';
import { maskTitle } from './secretText.js';
import type { EvidenceSummary } from './uploadEvidence.js';
import { writeGeneratedScript } from './writeScript.js';

import type { BoundStep, CaseStep, ExplorationCaps, ExplorationSession } from './types.js';

export type GeneratedScriptState = 'draft' | 'active' | 'flaky' | 'retired';

const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const revisionHashPattern = /^sha256:[0-9a-f]{64}$/;
const maxSteps = 200;
const maxOrigins = 32;
const maxReportedFindings = 20;

export interface GenerationContext {
  readonly orgId: string;
  readonly caseId: string;
  readonly caseTitle: string;
  readonly caseVersionNo: number;
  /** The linked catalogue case's annotation id: what the script carries as `evidgate.id`. */
  readonly annotationId?: string;
  readonly steps: readonly CaseStep[];
  readonly environmentKey: string;
  readonly baseUrl: string;
  readonly revisionHash: string;
  readonly allowedOrigins: readonly string[];
  readonly caps: ExplorationCaps;
  /** What the server lets this run keep of the pages; absent from a server that keeps nothing. */
  readonly capture?: CaptureAllowance;
}

/** Structural seams for the session guard and binding engine, so this module stays pure-injectable. */
export interface GenerateRunDeps<Playwright> {
  readonly getContext: (request: {
    readonly manual_test_case_id: string;
    readonly environment_key: string;
  }) => Promise<unknown>;
  readonly loadPlaywright: (cwd: string) => Promise<Playwright>;
  readonly openExplorationSession: (options: {
    readonly playwright: Playwright;
    readonly baseUrl: string;
    readonly allowedOrigins: readonly string[];
    readonly caps: ExplorationCaps;
    readonly seedPath?: string;
  }) => Promise<ExplorationSession>;
  readonly bindSteps: (
    session: ExplorationSession,
    steps: readonly CaseStep[],
    caps: ExplorationCaps,
    capture?: StepCapture,
  ) => Promise<readonly BoundStep[]>;
  readonly toStepBinding: (step: BoundStep) => ScriptStepBindingDto;
  readonly register: (
    request: RegisterGeneratedScriptRequest,
    fingerprint: string,
  ) => Promise<unknown>;
  /** Stores the captured files under the registered script. Never throws. */
  readonly uploadEvidence: (
    scriptId: string,
    captured: CaptureOutcome,
    maxFiles: number,
  ) => Promise<EvidenceSummary>;
}

export interface GenerateRunInput {
  readonly projectId: string;
  readonly caseId: string;
  readonly environmentKey: string;
  readonly seedPath?: string;
  readonly outDir: string;
  /** The working directory whose Playwright install is resolved (`process.cwd()`). */
  readonly cwd: string;
}

export interface GenerateRunResult {
  readonly scriptId: string;
  readonly state: GeneratedScriptState;
  readonly contentHash: string;
  readonly file: string;
  readonly bound: number;
  readonly unbound: number;
  readonly notApplicable: number;
  readonly evidence: EvidenceSummary;
}

function invalid(member: string): CliError {
  return new CliError(`the script generation context response is not valid (${member})`, {
    code: 'request_failed',
  });
}

function record(value: unknown, member: string): Record<string, unknown> {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) {
    throw invalid(member);
  }
  return value as Record<string, unknown>;
}

function text(body: Record<string, unknown>, key: string, member: string): string {
  const value = body[key];
  if (typeof value !== 'string') {
    throw invalid(member);
  }
  return value;
}

function uuidValue(value: unknown, member: string): string {
  if (typeof value !== 'string' || !uuidPattern.test(value)) {
    throw invalid(member);
  }
  return value.toLowerCase();
}

function integer(value: unknown, member: string, max: number): number {
  if (typeof value !== 'number' || !Number.isInteger(value) || value < 1 || value > max) {
    throw invalid(member);
  }
  return value;
}

function absoluteUrl(value: unknown, member: string): URL {
  if (typeof value !== 'string') {
    throw invalid(member);
  }
  let url: URL;
  try {
    url = new URL(value);
  } catch {
    throw invalid(member);
  }
  if (
    (url.protocol !== 'https:' && url.protocol !== 'http:') ||
    url.username !== '' ||
    url.password !== ''
  ) {
    throw invalid(member);
  }
  return url;
}

function allowedOrigins(value: unknown): string[] {
  if (!Array.isArray(value) || value.length === 0 || value.length > maxOrigins) {
    throw invalid('/environment/allowed_origins');
  }
  return value.map((entry) => {
    const url = absoluteUrl(entry, '/environment/allowed_origins');
    if (url.origin !== entry) {
      throw invalid('/environment/allowed_origins');
    }
    return url.origin;
  });
}

function readSteps(value: unknown): CaseStep[] {
  if (!Array.isArray(value) || value.length === 0 || value.length > maxSteps) {
    throw invalid('/manual_case/steps');
  }
  return value.map((raw) => {
    const step = record(raw, '/manual_case/steps');
    return {
      no: integer(step['no'], '/manual_case/steps/no', maxSteps),
      action: text(step, 'action', '/manual_case/steps/action'),
      expected: text(step, 'expected', '/manual_case/steps/expected'),
    };
  });
}

function readCaps(value: unknown): ExplorationCaps {
  const body = record(value, '/caps');
  const max = Number.MAX_SAFE_INTEGER;
  return {
    pages: integer(body['pages'], '/caps/pages', max),
    steps: integer(body['steps'], '/caps/steps', maxSteps),
    seconds: integer(body['seconds'], '/caps/seconds', max),
    dom_bytes: integer(body['dom_bytes'], '/caps/dom_bytes', max),
  };
}

function flag(body: Record<string, unknown>, key: string): boolean {
  const value = body[key];
  if (typeof value !== 'boolean') {
    throw invalid(`/capture/${key}`);
  }
  return value;
}

/** The caps may be lower than this client's own; a higher one is bounded where it is used. */
function readCapture(value: unknown): CaptureAllowance {
  const body = record(value, '/capture');
  const cap = (key: string): number =>
    integer(body[key], `/capture/${key}`, Number.MAX_SAFE_INTEGER);
  return {
    a11y_snapshot: flag(body, 'a11y_snapshot'),
    screenshot: flag(body, 'screenshot'),
    max_files: cap('max_files'),
    max_screenshots: cap('max_screenshots'),
  };
}

/**
 * The linked case's annotation id, or `undefined` for an unlinked case. The two link members are
 * null together: a link with no annotation id would emit a script nothing can ever match.
 */
function linkedAnnotationId(manualCase: Record<string, unknown>): string | undefined {
  const link = manualCase['test_case_id'] ?? null;
  const annotationId = manualCase['annotation_id'] ?? null;
  if (link === null && annotationId === null) return undefined;
  // One null without the other fails here, naming the member that is missing.
  uuidValue(link, '/manual_case/test_case_id');
  return uuidValue(annotationId, '/manual_case/annotation_id');
}

/**
 * Validates the route-1 body before anything else runs. Each member is checked for its
 * declared shape; a refusal names the member only and never echoes its value.
 */
export function readGenerationContext(
  data: unknown,
  requested: { readonly caseId: string; readonly environmentKey: string },
): GenerationContext {
  const root = record(data, 'body');
  const orgId = uuidValue(root['org_id'], '/org_id');
  const manualCase = record(root['manual_case'], '/manual_case');
  const caseId = uuidValue(manualCase['id'], '/manual_case/id');
  if (caseId !== requested.caseId.toLowerCase()) {
    throw invalid('/manual_case/id');
  }
  const annotationId = linkedAnnotationId(manualCase);
  const environment = record(root['environment'], '/environment');
  const environmentKey = text(environment, 'key', '/environment/key');
  if (environmentKey !== requested.environmentKey) {
    throw invalid('/environment/key');
  }
  const baseUrl = absoluteUrl(environment['base_url'], '/environment/base_url');
  const revisionHash = text(environment, 'revision_hash', '/environment/revision_hash');
  if (!revisionHashPattern.test(revisionHash)) {
    throw invalid('/environment/revision_hash');
  }
  const origins = allowedOrigins(environment['allowed_origins']);
  if (!origins.includes(baseUrl.origin)) {
    throw invalid('/environment/base_url');
  }
  return {
    orgId,
    caseId,
    caseTitle: text(manualCase, 'title', '/manual_case/title'),
    caseVersionNo: integer(manualCase['version_no'], '/manual_case/version_no', 2147483647),
    ...(annotationId === undefined ? {} : { annotationId }),
    steps: readSteps(manualCase['steps']),
    environmentKey,
    baseUrl: baseUrl.href,
    revisionHash,
    allowedOrigins: origins,
    caps: readCaps(root['caps']),
    ...(root['capture'] === undefined ? {} : { capture: readCapture(root['capture']) }),
  };
}

/** Validates the register answer against the script that was written. */
function readRegistered(
  data: unknown,
  identity: { readonly scriptId: string; readonly contentHash: string },
): { readonly state: GeneratedScriptState } {
  const body = record(data, 'body');
  const scriptId = typeof body['script_id'] === 'string' ? body['script_id'].toLowerCase() : '';
  if (scriptId !== identity.scriptId || body['content_hash'] !== identity.contentHash) {
    throw new CliError('the registered script did not match the generated script', {
      code: 'request_failed',
    });
  }
  const state = body['state'];
  if (state !== 'draft' && state !== 'active' && state !== 'flaky' && state !== 'retired') {
    throw new CliError('the registered script state was not valid', { code: 'request_failed' });
  }
  return { state };
}

function countSteps(steps: readonly BoundStep[]): {
  bound: number;
  unbound: number;
  notApplicable: number;
} {
  let bound = 0;
  let unbound = 0;
  let notApplicable = 0;
  for (const step of steps) {
    if (step.state === 'bound') bound += 1;
    else if (step.state === 'unbound') unbound += 1;
    else notApplicable += 1;
  }
  return { bound, unbound, notApplicable };
}

async function loadContext<Playwright>(
  input: GenerateRunInput,
  deps: GenerateRunDeps<Playwright>,
): Promise<GenerationContext> {
  return readGenerationContext(
    await deps.getContext({
      manual_test_case_id: input.caseId,
      environment_key: input.environmentKey,
    }),
    { caseId: input.caseId, environmentKey: input.environmentKey },
  );
}

async function explore<Playwright>(
  input: GenerateRunInput,
  context: GenerationContext,
  deps: GenerateRunDeps<Playwright>,
  capture: StepCapture | undefined,
): Promise<readonly BoundStep[]> {
  const playwright = await deps.loadPlaywright(input.cwd);
  const session = await deps.openExplorationSession({
    playwright,
    baseUrl: context.baseUrl,
    allowedOrigins: context.allowedOrigins,
    caps: context.caps,
    ...(input.seedPath === undefined ? {} : { seedPath: input.seedPath }),
  });
  let boundSteps: readonly BoundStep[];
  try {
    boundSteps = await deps.bindSteps(session, context.steps, context.caps, capture);
  } finally {
    await session.close().catch(() => undefined);
  }
  if (boundSteps.length !== context.steps.length) {
    throw new CliError('the binding engine returned a different number of steps', {
      code: 'exploration_failed',
    });
  }
  return boundSteps;
}

function lintRefusal(message: string, details: readonly string[] = []): CliError {
  return new CliError(`${message}; nothing was written or registered`, {
    code: 'locator_policy_violation',
    details,
  });
}

/** Refuses a script the lint does not accept, naming ids and positions only. */
async function requireLintedScript(source: string): Promise<void> {
  let result: LintResult;
  try {
    // Imported here, not at the top, so that no other command loads the TypeScript compiler.
    const { lintScript } = await import('@evidgate/healing-validator');
    result = lintScript(source);
  } catch {
    throw lintRefusal('the generated script could not be linted');
  }
  if (result.verdict === 'accept') return;
  throw lintRefusal(
    'the generated script failed lint',
    result.findings.slice(0, maxReportedFindings).map((finding) => {
      const step = finding.step === undefined ? '' : ` step=${finding.step}`;
      return `rule=${finding.rule_id} reason=${finding.reason_code} line=${finding.line} column=${finding.column}${step}`;
    }),
  );
}

function registrationRequest<Playwright>(
  context: GenerationContext,
  identity: { readonly content: string; readonly contentHash: string },
  boundSteps: readonly BoundStep[],
  deps: GenerateRunDeps<Playwright>,
): RegisterGeneratedScriptRequest {
  return {
    manual_test_case_id: context.caseId,
    manual_test_case_version_no: context.caseVersionNo,
    environment_key: context.environmentKey,
    environment_revision_hash: context.revisionHash,
    content: identity.content,
    content_hash: identity.contentHash,
    // Only a script that passed gets here. The server does not take the client's word for it.
    lint_state: 'passed',
    steps: boundSteps.map((step) => deps.toStepBinding(step)),
  };
}

export async function runGenerate<Playwright>(
  input: GenerateRunInput,
  deps: GenerateRunDeps<Playwright>,
): Promise<GenerateRunResult> {
  const context = await loadContext(input, deps);
  const capture = openCapture(context.capture);
  const boundSteps = await explore(input, context, deps, capture);
  const body = emitScriptBody({
    title: maskTitle(context.caseTitle),
    ...(context.annotationId === undefined ? {} : { annotationId: context.annotationId }),
    baseUrl: context.baseUrl,
    steps: boundSteps,
  });
  const identity = deriveScriptIdentity({
    orgId: context.orgId,
    projectId: input.projectId,
    caseId: context.caseId,
    caseVersionNo: context.caseVersionNo,
    environmentKey: context.environmentKey,
    environmentRevisionHash: context.revisionHash,
    body,
  });
  await requireLintedScript(identity.content);
  const file = await writeGeneratedScript(input.outDir, identity.scriptId, identity.content);
  const answer = await deps.register(
    registrationRequest(context, identity, boundSteps, deps),
    identity.fingerprint,
  );
  const registered = readRegistered(answer, identity);
  // Only now: the files are stored under the script, so it has to exist.
  const evidence =
    capture === undefined || context.capture === undefined
      ? { stored: 0, skipped: 0, failed: 0, reasons: {} }
      : await deps.uploadEvidence(
          identity.scriptId,
          capture.outcome(
            new Set(boundSteps.filter((step) => step.state === 'bound').map((step) => step.no)),
          ),
          fileLimit(context.capture),
        );
  return {
    evidence,
    scriptId: identity.scriptId,
    state: registered.state,
    contentHash: identity.contentHash,
    file,
    ...countSteps(boundSteps),
  };
}
