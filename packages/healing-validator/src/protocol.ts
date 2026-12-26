// One request line in, one response line out. `contracts/healing/validation-request.v1.json` and
// `validation-response.v1.json` are the schemas; this accepts exactly the request shape.
import { applyTo } from './apply.js';
import { withinBudget } from './budget.js';
import { readHealingPatch, type HealingPatch } from './healingPatch.js';
import { parseJsonLine, type InputRead, type LineRefusal } from './jsonLine.js';
import { inspectScript } from './lint.js';
import { resetParser } from './parse.js';
import { REASON_SPEC_VERSION, type RuleId } from './rules.js';
import { judgePatch, refusedVerdict, VERDICT_BUDGET_MS } from './validate.js';

import type { PatchVerdict } from './types.js';

const MAX_KNOWN_TEST_IDS = 200;
const MAX_TEST_ID_LENGTH = 200;

const requestIdPattern = /^[A-Za-z0-9._-]{1,64}$/;

const requestMembers: Readonly<Record<string, true>> = {
  request_id: true,
  spec_version: true,
  baseline_source: true,
  patch: true,
  patched_source: true,
  known_test_ids: true,
};

/** Exit 0: the request was judged. Exit 2: the request itself was refused. */
export interface Answer {
  readonly exitCode: 0 | 2;
  /** One line, terminator included. */
  readonly line: string;
}

type Proposal = { readonly patch: HealingPatch } | { readonly patchedSource: string };

interface Request {
  readonly requestId: string;
  readonly baselineSource: string;
  readonly knownTestIds: readonly string[];
  readonly proposal: Proposal;
}

function isObject(value: unknown): value is Readonly<Record<string, unknown>> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/** The id to answer under, when the request has one that may be echoed. */
function requestIdOf(value: unknown): string | null {
  if (!isObject(value)) return null;
  const id = value.request_id;
  return typeof id === 'string' && requestIdPattern.test(id) ? id : null;
}

/** The schema bounds each id in code points. */
function isTestId(value: unknown): value is string {
  if (typeof value !== 'string' || value.length > MAX_TEST_ID_LENGTH * 2) return false;
  const points = [...value].length;
  return points >= 1 && points <= MAX_TEST_ID_LENGTH;
}

function readTestIds(value: unknown): readonly string[] | undefined {
  if (value === undefined) return [];
  return Array.isArray(value) && value.length <= MAX_KNOWN_TEST_IDS && value.every(isTestId)
    ? value
    : undefined;
}

function readProposal(value: Readonly<Record<string, unknown>>): Proposal | undefined {
  const { patch, patched_source: patchedSource } = value;
  if (patch === undefined) {
    return typeof patchedSource === 'string' ? { patchedSource } : undefined;
  }
  if (patchedSource !== undefined) return undefined;
  const read = readHealingPatch(patch);
  return read === undefined ? undefined : { patch: read };
}

/** `value` comes from parsed JSON, so an absent member is the only way to read `undefined`. */
function readRequest(value: unknown): Request | undefined {
  if (!isObject(value)) return undefined;
  if (!Object.keys(value).every((key) => Object.hasOwn(requestMembers, key))) return undefined;
  const requestId = requestIdOf(value);
  const baselineSource = value.baseline_source;
  const knownTestIds = readTestIds(value.known_test_ids);
  const proposal = readProposal(value);
  if (value.spec_version !== REASON_SPEC_VERSION || typeof baselineSource !== 'string') {
    return undefined;
  }
  if (requestId === null || knownTestIds === undefined || proposal === undefined) return undefined;
  return { requestId, baselineSource, knownTestIds, proposal };
}

function judged(request: Request): PatchVerdict {
  const baseline = inspectScript(request.baselineSource);
  const { proposal, knownTestIds } = request;
  if ('patchedSource' in proposal) {
    return judgePatch(baseline, proposal.patchedSource, knownTestIds);
  }
  const applied = applyTo(request.baselineSource, baseline, proposal.patch);
  return applied.ok
    ? judgePatch(baseline, applied.patched, knownTestIds)
    : refusedVerdict(applied.rule);
}

/** Applying and judging share one budget; whatever stops them is a refusal. */
function verdictFor(request: Request): PatchVerdict {
  try {
    return withinBudget(() => judged(request), VERDICT_BUDGET_MS);
  } catch {
    resetParser();
    return refusedVerdict('input_syntax');
  }
}

/** Members in the order of the response schema; `JSON.stringify` drops an absent reason. */
function responseLine(requestId: string | null, verdict: PatchVerdict): string {
  return `${JSON.stringify({
    request_id: requestId,
    verdict: verdict.verdict,
    reason_code: verdict.reason_code,
    reason_spec_version: verdict.reason_spec_version,
    checks: verdict.checks,
    ast_diff_summary: verdict.ast_diff_summary,
    patched_content_hash: verdict.patched_content_hash,
  })}\n`;
}

const refusalRules: Readonly<Record<LineRefusal, RuleId>> = {
  input_invalid: 'input_syntax',
  patch_too_large: 'input_size',
};

function refusal(code: LineRefusal, requestId: string | null): Answer {
  return { exitCode: 2, line: responseLine(requestId, refusedVerdict(refusalRules[code])) };
}

/** The whole answer to what was read from standard input. */
export function answerFor(read: InputRead): Answer {
  if (read.kind === 'too_large') return refusal('patch_too_large', null);
  // An input that never ended is not a request.
  if (read.kind === 'timeout') return refusal('input_invalid', null);
  const parsed = parseJsonLine(read.bytes);
  if (!parsed.ok) return refusal(parsed.code, null);
  const request = readRequest(parsed.value);
  if (request === undefined) return refusal('input_invalid', requestIdOf(parsed.value));
  return { exitCode: 0, line: responseLine(request.requestId, verdictFor(request)) };
}
