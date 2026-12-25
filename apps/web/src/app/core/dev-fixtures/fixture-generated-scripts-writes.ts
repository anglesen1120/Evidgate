// The generated-scripts fixture writes: approve, stability-check, activate and retire. They mutate
// the scenario's state so a following read shows the new revision, state and version, and they
// refuse by themselves when the request is stale, mismatched or against the script's own facts.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type {
  ApproveGeneratedScriptResponse,
  ScriptRetireReason,
  ScriptStabilityCheckResponse,
  ScriptStateResponse,
} from '@evidgate/sdk';
import type { FixtureEntry } from './fixture-catalog';
import {
  hashMismatch,
  idempotencyConflict,
  invalidTransition,
  refusalFor,
  stabilityInsufficient,
  unprocessable,
} from './fixture-generated-scripts-answers';
import { SCRIPT_ACTOR, digestOf, type ScriptSpec } from './fixture-generated-scripts-corpus';
import {
  bindingCounts,
  type PublishedRevision,
  type ScriptMutable,
  type ScriptsFixtureState,
} from './fixture-generated-scripts-state';
import { newestFirst, stabilityOf } from './fixture-generated-scripts-stability';

interface ActivationRefusal {
  readonly reason: string;
  readonly limit?: number;
  readonly actual?: number;
}

const APPROVE_FORBIDDEN = 'script:generate is required to approve a generated script.';
const STABILITY_FORBIDDEN =
  'script:generate is required to recompute the stability of a generated script.';
const ACTIVATE_FORBIDDEN = 'script:generate is required to activate a generated script.';
const RETIRE_FORBIDDEN = 'script:generate is required to retire a generated script.';
const APPROVE_REFUSED = 'The generated script cannot be approved in its current state.';
const ACTIVATE_REFUSED = 'The generated script cannot be activated in its current state.';
const RETIRE_REFUSED = 'Only a flaky generated script can be retired.';
const CONTENT_HASH_PATTERN = /^sha256:[0-9a-f]{64}$/;

const WRITE_OUTCOMES: Readonly<Record<string, true>> = {
  ok: true,
  lost: true,
  'lost-always': true,
  'lost-before-commit': true,
};
const ACTIVATE_FORCED: Readonly<Record<string, ActivationRefusal>> = {
  'approval-missing': { reason: 'approval_missing' },
  'unbound-steps': { reason: 'unbound_steps' },
  'no-counted-runs': { reason: 'no_counted_runs' },
  'green-runs-missing': { reason: 'green_runs_missing', limit: 3, actual: 1 },
};
const APPROVE_FORCED: Readonly<Record<string, string>> = {
  'script-retired': 'script_retired',
  'unbound-steps': 'unbound_steps',
  'lint-failed': 'lint_failed',
  'case-not-approved': 'case_not_approved',
};

function isRetireReason(value: string): value is ScriptRetireReason {
  return (
    value === 'superseded' ||
    value === 'obsolete_case' ||
    value === 'replaced_by_new_generation' ||
    value === 'withdrawn'
  );
}

function bodyRecord(body: unknown): Record<string, unknown> | undefined {
  // The browser HTTP client serializes a JSON body to text before it reaches a fixture.
  let value: unknown = body;
  if (typeof value === 'string') {
    try {
      value = JSON.parse(value);
    } catch {
      return undefined;
    }
  }
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return undefined;
  return value as Record<string, unknown>;
}

function revisionAnswer(
  spec: ScriptSpec,
  revision: PublishedRevision,
): ApproveGeneratedScriptResponse {
  return {
    script_id: spec.id,
    revision_id: digestOf(`revision:${spec.id}`),
    content_hash: revision.contentHash,
    lint_state: revision.lintState,
    approved_by: SCRIPT_ACTOR,
    approved_at: revision.approvedAt,
  };
}

function forcedApproveRefusal(
  request: HttpRequest<unknown>,
  operation: string,
  variant: string,
): FixtureEntry | undefined {
  if (variant === 'idempotency-conflict') return idempotencyConflict(request, operation);
  if (variant === 'hash-mismatch') return hashMismatch(request, operation);
  const forcedReason = Object.hasOwn(APPROVE_FORCED, variant) ? APPROVE_FORCED[variant] : undefined;
  if (forcedReason === undefined) return undefined;
  return invalidTransition(request, operation, APPROVE_REFUSED, [
    { path: '/state', reason: forcedReason },
  ]);
}

function approveHash(request: HttpRequest<unknown>, operation: string): string | FixtureEntry {
  const contentHash = bodyRecord(request.body)?.['content_hash'];
  if (typeof contentHash !== 'string' || !CONTENT_HASH_PATTERN.test(contentHash)) {
    return unprocessable(
      request,
      operation,
      '/content_hash',
      contentHash === undefined ? 'required' : 'invalid',
    );
  }
  return contentHash;
}

function approveObstacle(script: ScriptMutable): { path: string; reason: string } | undefined {
  if (script.state === 'retired') return { path: '/state', reason: 'script_retired' };
  if (bindingCounts(script.spec.steps).unbound > 0) {
    return { path: '/steps', reason: 'unbound_steps' };
  }
  if (script.spec.lintState === 'failed') return { path: '/lint_state', reason: 'lint_failed' };
  if (script.spec.caseNotApproved) {
    return { path: '/manual_case', reason: 'case_not_approved' };
  }
  return undefined;
}

function publishRevision(spec: ScriptSpec): PublishedRevision {
  return {
    approvedAt: new Date().toISOString(),
    contentHash: spec.contentHash,
    lintState: spec.lintState === 'unavailable' ? 'unavailable' : 'passed',
  };
}

function activationObstacle(
  script: ScriptMutable,
): ActivationRefusal | 'invalid_transition' | undefined {
  if (script.state === 'retired') return 'invalid_transition';
  if (script.revision === null) return { reason: 'approval_missing' };
  if (bindingCounts(script.spec.steps).unbound > 0) return { reason: 'unbound_steps' };
  const computed = stabilityOf(script.runs);
  if (computed.counted.length === 0) return { reason: 'no_counted_runs' };
  if (computed.greenStreak < 3) {
    return { reason: 'green_runs_missing', limit: 3, actual: computed.greenStreak };
  }
  return undefined;
}

export class GeneratedScriptsFixtureWrites {
  constructor(private readonly state: ScriptsFixtureState) {}

  approve(
    request: HttpRequest<unknown>,
    scriptId: string,
    variant: string,
  ): FixtureEntry | undefined {
    const script = this.state.mutableOf(scriptId);
    if (script === undefined) return undefined;
    const operation = 'approveGeneratedScript';
    const refusal = refusalFor(request, operation, variant, APPROVE_FORBIDDEN, script.version);
    if (refusal !== undefined) return refusal;
    const forced = forcedApproveRefusal(request, operation, variant);
    if (forced !== undefined) return forced;
    if (!Object.hasOwn(WRITE_OUTCOMES, variant)) return undefined;
    const contentHash = approveHash(request, operation);
    if (typeof contentHash !== 'string') return contentHash;
    const fingerprint = `${operation}|${scriptId}|${contentHash}`;
    const start = this.state.beginWrite(request, operation, fingerprint, variant);
    if (start.kind === 'answer') return start.entry;
    const stale = this.state.ifMatchCheck(request, operation, script.version);
    if (stale !== undefined) return stale;
    if (contentHash !== script.spec.contentHash) return hashMismatch(request, operation);
    if (script.revision !== null) {
      const existing = revisionAnswer(script.spec, script.revision);
      return this.state.finishWrite(
        request,
        operation,
        start.key,
        fingerprint,
        variant,
        200,
        existing,
      );
    }
    const obstacle = approveObstacle(script);
    if (obstacle !== undefined) {
      return invalidTransition(request, operation, APPROVE_REFUSED, [obstacle]);
    }
    const revision = publishRevision(script.spec);
    script.revision = revision;
    const answer = revisionAnswer(script.spec, revision);
    return this.state.finishWrite(request, operation, start.key, fingerprint, variant, 201, answer);
  }

  stabilityCheck(
    request: HttpRequest<unknown>,
    scriptId: string,
    variant: string,
  ): FixtureEntry | undefined {
    const script = this.state.mutableOf(scriptId);
    if (script === undefined) return undefined;
    const operation = 'checkGeneratedScriptStability';
    const refusal = refusalFor(request, operation, variant, STABILITY_FORBIDDEN);
    if (refusal !== undefined) return refusal;
    if (variant === 'idempotency-conflict') return idempotencyConflict(request, operation);
    if (!Object.hasOwn(WRITE_OUTCOMES, variant)) return undefined;
    const fingerprint = `${operation}|${scriptId}`;
    const start = this.state.beginWrite(request, operation, fingerprint, variant);
    if (start.kind === 'answer') return start.entry;
    const before = script.state;
    this.applyStabilityPolicy(script);
    const computed = stabilityOf(script.runs);
    const body: ScriptStabilityCheckResponse = {
      state: script.state,
      changed: script.state !== before,
      signal: computed.signal,
      runs: newestFirst(script.runs).slice(0, 20),
    };
    return this.state.finishWrite(request, operation, start.key, fingerprint, variant, 200, body);
  }

  /** The run policy the served stability-check and activate share; only the four named moves. */
  private applyStabilityPolicy(script: ScriptMutable): void {
    const computed = stabilityOf(script.runs);
    const unbound = bindingCounts(script.spec.steps).unbound;
    if (
      script.state === 'draft' &&
      script.revision !== null &&
      unbound === 0 &&
      computed.signal === 'stable'
    ) {
      script.state = 'active';
      script.activatedAt = new Date().toISOString();
      script.version++;
      return;
    }
    if (script.state === 'active' && computed.signal === 'unstable') {
      script.state = 'flaky';
      script.version++;
      return;
    }
    if (script.state === 'flaky' && computed.signal === 'stable') {
      script.state = 'active';
      script.activatedAt = new Date().toISOString();
      script.version++;
    }
  }

  activate(
    request: HttpRequest<unknown>,
    scriptId: string,
    variant: string,
  ): FixtureEntry | undefined {
    const script = this.state.mutableOf(scriptId);
    if (script === undefined) return undefined;
    const operation = 'activateGeneratedScript';
    const refusal = refusalFor(request, operation, variant, ACTIVATE_FORBIDDEN, script.version);
    if (refusal !== undefined) return refusal;
    if (variant === 'idempotency-conflict') return idempotencyConflict(request, operation);
    if (variant === 'invalid-transition') {
      return invalidTransition(request, operation, ACTIVATE_REFUSED);
    }
    const forced = Object.hasOwn(ACTIVATE_FORCED, variant) ? ACTIVATE_FORCED[variant] : undefined;
    if (forced !== undefined) {
      return stabilityInsufficient(request, operation, forced.reason, forced.limit, forced.actual);
    }
    if (!Object.hasOwn(WRITE_OUTCOMES, variant)) return undefined;
    const fingerprint = `${operation}|${scriptId}`;
    const start = this.state.beginWrite(request, operation, fingerprint, variant);
    if (start.kind === 'answer') return start.entry;
    const stale = this.state.ifMatchCheck(request, operation, script.version);
    if (stale !== undefined) return stale;
    if (script.state === 'active') {
      const unchanged: ScriptStateResponse = { state: 'active', changed: false };
      return this.state.finishWrite(
        request,
        operation,
        start.key,
        fingerprint,
        variant,
        200,
        unchanged,
      );
    }
    const obstacle = activationObstacle(script);
    if (obstacle === 'invalid_transition') {
      return invalidTransition(request, operation, ACTIVATE_REFUSED);
    }
    if (obstacle !== undefined) {
      return stabilityInsufficient(
        request,
        operation,
        obstacle.reason,
        obstacle.limit,
        obstacle.actual,
      );
    }
    script.state = 'active';
    script.activatedAt = new Date().toISOString();
    script.version++;
    const activated: ScriptStateResponse = { state: 'active', changed: true };
    return this.state.finishWrite(
      request,
      operation,
      start.key,
      fingerprint,
      variant,
      200,
      activated,
    );
  }

  retire(
    request: HttpRequest<unknown>,
    scriptId: string,
    variant: string,
  ): FixtureEntry | undefined {
    const script = this.state.mutableOf(scriptId);
    if (script === undefined) return undefined;
    const operation = 'retireGeneratedScript';
    const refusal = refusalFor(request, operation, variant, RETIRE_FORBIDDEN);
    if (refusal !== undefined) return refusal;
    if (variant === 'idempotency-conflict') return idempotencyConflict(request, operation);
    if (variant === 'invalid-transition') {
      return invalidTransition(request, operation, RETIRE_REFUSED);
    }
    if (!Object.hasOwn(WRITE_OUTCOMES, variant)) return undefined;
    const reason = bodyRecord(request.body)?.['reason'];
    if (typeof reason !== 'string' || !isRetireReason(reason)) {
      return unprocessable(
        request,
        operation,
        '/reason',
        reason === undefined ? 'required' : 'invalid',
      );
    }
    const fingerprint = `${operation}|${scriptId}|${reason}`;
    const start = this.state.beginWrite(request, operation, fingerprint, variant);
    if (start.kind === 'answer') return start.entry;
    if (script.state === 'retired') {
      const unchanged: ScriptStateResponse = { state: 'retired', changed: false };
      return this.state.finishWrite(
        request,
        operation,
        start.key,
        fingerprint,
        variant,
        200,
        unchanged,
      );
    }
    if (script.state !== 'flaky') {
      return invalidTransition(request, operation, RETIRE_REFUSED);
    }
    script.state = 'retired';
    script.retiredAt = new Date().toISOString();
    script.retireReason = reason;
    script.version++;
    const retired: ScriptStateResponse = { state: 'retired', changed: true };
    return this.state.finishWrite(
      request,
      operation,
      start.key,
      fingerprint,
      variant,
      200,
      retired,
    );
  }
}
