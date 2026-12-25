// The generated-scripts fixture state: one mutable script per corpus definition, the supplied
// version, revision, runs and state that list/detail render and writes change, plus the per-key
// idempotency records of the writes. Everything a re-read shows comes from this one object.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type {
  GeneratedScriptDetailDto,
  GeneratedScriptListItemDto,
  ScriptRetireReason,
  ScriptRunEvidenceDto,
  ScriptStepBindingDto,
} from '@evidgate/sdk';
import type { FixtureEntry } from './fixture-catalog';
import { answer } from './fixture-requirement-seed';
import {
  idempotencyConflict,
  lostEntry,
  preconditionFailed,
  unprocessable,
} from './fixture-generated-scripts-answers';
import {
  SCRIPT_ENVIRONMENT,
  type ScriptSpec,
  type ScriptState,
} from './fixture-generated-scripts-corpus';
import { scriptSpecOf } from './fixture-generated-scripts-filler';
import { newestFirst, stabilityOf } from './fixture-generated-scripts-stability';

export interface PublishedRevision {
  readonly approvedAt: string;
  readonly contentHash: string;
  readonly lintState: 'passed' | 'unavailable';
}

export interface ScriptMutable {
  readonly spec: ScriptSpec;
  state: ScriptState;
  version: number;
  revision: PublishedRevision | null;
  runs: ScriptRunEvidenceDto[];
  activatedAt?: string;
  retiredAt?: string;
  retireReason?: ScriptRetireReason;
}

interface IdempotencyRecord {
  readonly fingerprint: string;
  readonly entry: FixtureEntry;
}

export type WriteStart =
  | { readonly kind: 'answer'; readonly entry: FixtureEntry }
  | { readonly kind: 'key'; readonly key: string };

export function bindingCounts(steps: readonly ScriptStepBindingDto[]): {
  readonly bound: number;
  readonly unbound: number;
  readonly notApplicable: number;
} {
  let bound = 0;
  let unbound = 0;
  let notApplicable = 0;
  for (const step of steps) {
    if (step.binding_state === 'bound') bound++;
    else if (step.binding_state === 'unbound') unbound++;
    else notApplicable++;
  }
  return { bound, unbound, notApplicable };
}

function caseRefOf(spec: ScriptSpec): GeneratedScriptDetailDto['manual_case'] {
  return { id: spec.caseId, code: spec.caseCode, version_no: spec.caseVersionNo };
}

export function listItemOf(state: ScriptMutable): GeneratedScriptListItemDto {
  const computed = stabilityOf(state.runs);
  const counts = bindingCounts(state.spec.steps);
  return {
    script_id: state.spec.id,
    manual_case: caseRefOf(state.spec),
    environment_key: SCRIPT_ENVIRONMENT,
    state: state.state,
    bound_count: counts.bound,
    unbound_count: counts.unbound,
    not_applicable_count: counts.notApplicable,
    lint_state: state.spec.lintState,
    revision_state: state.revision === null ? 'none' : 'approved',
    created_at: state.spec.createdAt,
    stability: {
      signal: computed.signal,
      ...(computed.build === undefined ? {} : { build: computed.build }),
    },
  };
}

export function detailOf(state: ScriptMutable): GeneratedScriptDetailDto {
  const computed = stabilityOf(state.runs);
  return {
    script_id: state.spec.id,
    manual_case: caseRefOf(state.spec),
    environment_key: SCRIPT_ENVIRONMENT,
    state: state.state,
    version: state.version,
    content_hash: state.spec.contentHash,
    lint_state: state.spec.lintState,
    revision:
      state.revision === null
        ? { state: 'none' }
        : {
            state: 'approved',
            content_hash: state.revision.contentHash,
            approved_at: state.revision.approvedAt,
            lint_state: state.revision.lintState,
          },
    steps: [...state.spec.steps],
    created_at: state.spec.createdAt,
    stability: { signal: computed.signal, runs: newestFirst(state.runs).slice(0, 20) },
    ...(state.activatedAt === undefined ? {} : { activated_at: state.activatedAt }),
    ...(state.retiredAt === undefined ? {} : { retired_at: state.retiredAt }),
    ...(state.retireReason === undefined ? {} : { retire_reason: state.retireReason }),
  };
}

export class ScriptsFixtureState {
  private readonly scripts = new Map<string, ScriptMutable>();
  private readonly writes = new Map<string, IdempotencyRecord>();

  /** The script behind `id`, seeded from its corpus definition; `undefined` for an unknown id. */
  mutableOf(id: string): ScriptMutable | undefined {
    const existing = this.scripts.get(id);
    if (existing !== undefined) return existing;
    const spec = scriptSpecOf(id);
    if (spec === undefined) return undefined;
    const revision: PublishedRevision | null =
      spec.approvedAt === undefined
        ? null
        : {
            approvedAt: spec.approvedAt,
            contentHash: spec.contentHash,
            lintState: spec.lintState === 'unavailable' ? 'unavailable' : 'passed',
          };
    const created: ScriptMutable = {
      spec,
      state: spec.state,
      version: 1,
      revision,
      runs: [...spec.runs],
      ...(spec.activatedAt === undefined ? {} : { activatedAt: spec.activatedAt }),
      ...(spec.retiredAt === undefined ? {} : { retiredAt: spec.retiredAt }),
      ...(spec.retireReason === undefined ? {} : { retireReason: spec.retireReason }),
    };
    this.scripts.set(id, created);
    return created;
  }

  /**
   * The idempotency gate of a write: a missing key is 400, a key replayed for a different request
   * is 409 idempotency_conflict, and an exact replay answers what the first attempt answered
   * without running the write again. `lost-before-commit` drops the answer with nothing stored.
   */
  beginWrite(
    request: HttpRequest<unknown>,
    operation: string,
    fingerprint: string,
    variant: string,
  ): WriteStart {
    const key = request.headers.get('Idempotency-Key');
    if (key === null || key === '') {
      return {
        kind: 'answer',
        entry: unprocessable(request, operation, '/header/Idempotency-Key', 'required', 400),
      };
    }
    const prior = this.writes.get(key);
    if (prior !== undefined) {
      if (prior.fingerprint !== fingerprint) {
        return { kind: 'answer', entry: idempotencyConflict(request, operation) };
      }
      const entry = variant === 'lost-always' ? lostEntry(request, operation) : prior.entry;
      return { kind: 'answer', entry };
    }
    if (variant === 'lost-before-commit') {
      return { kind: 'answer', entry: lostEntry(request, operation) };
    }
    return { kind: 'key', key };
  }

  /** Stores the success answer under its key and drops the answer when the variant asks for it. */
  finishWrite(
    request: HttpRequest<unknown>,
    operation: string,
    key: string,
    fingerprint: string,
    variant: string,
    status: number,
    body: unknown,
  ): FixtureEntry {
    const entry = answer(operation, body, { status });
    this.writes.set(key, { fingerprint, entry });
    return variant === 'lost' || variant === 'lost-always' ? lostEntry(request, operation) : entry;
  }

  /** Checks an `If-Match` header against the script version: 422 when malformed, 412 when stale. */
  ifMatchCheck(
    request: HttpRequest<unknown>,
    operation: string,
    version: number,
  ): FixtureEntry | undefined {
    const header = request.headers.get('If-Match');
    if (header === null) return unprocessable(request, operation, '/header/If-Match', 'required');
    if (!/^"\d+"$/.test(header)) {
      return unprocessable(request, operation, '/header/If-Match', 'malformed');
    }
    if (header !== `"${version}"`) return preconditionFailed(request, operation, version);
    return undefined;
  }
}
