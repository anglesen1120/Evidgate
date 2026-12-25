// The 100 computed filler rows of the generated-scripts long-list variant, plus the id lookup over
// the named and filler scripts: an id the corpus does not know is answered by no fixture at all.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import {
  FILLER_ROW_COUNT,
  NAMED_SPECS,
  caseIdOf,
  createdAgo,
  mainBuild,
  nameOf,
  runEvidence,
  runFinished,
  specOf,
  type ScriptDefinition,
  type ScriptSpec,
  type ScriptState,
} from './fixture-generated-scripts-corpus';

function fillerSpec(seq: number): ScriptSpec {
  const id = `018f0000-0000-7000-8000-00000000b${seq.toString(16).padStart(3, '0')}`;
  const states: readonly ScriptState[] = ['draft', 'active', 'flaky', 'retired'];
  const state = states[seq % states.length] ?? 'draft';
  const caseIndex = seq % 10;
  const retired = state === 'retired';
  const def: ScriptDefinition = {
    id,
    caseId: caseIdOf(caseIndex),
    caseCode: nameOf(caseIndex),
    caseVersionNo: 1,
    state,
    lintState: seq % 7 === 0 ? 'failed' : 'passed',
    steps: 2 + (seq % 3),
    runs:
      state === 'active'
        ? [
            runEvidence(200 + seq * 3, 'green', runFinished(1), mainBuild),
            runEvidence(201 + seq * 3, 'green', runFinished(2), mainBuild),
            runEvidence(202 + seq * 3, 'green', runFinished(3), mainBuild),
          ]
        : [],
    ...(retired
      ? { retiredAt: createdAgo(20 + seq), retireReason: 'withdrawn' as const }
      : state === 'draft' && seq % 2 === 1
        ? {}
        : { approvedAt: createdAgo(20 + seq) }),
    ...(state === 'active' ? { activatedAt: createdAgo(20 + seq) } : {}),
  };
  return specOf(def, createdAgo(20 + seq));
}

/** The filler rows: 100 older scripts for the long-list variant. */
export const FILLER_SPECS: readonly ScriptSpec[] = Array.from(
  { length: FILLER_ROW_COUNT },
  (_, seq) => fillerSpec(seq + 1),
);

const SPECS_BY_ID = new Map<string, ScriptSpec>(
  [...NAMED_SPECS, ...FILLER_SPECS].map((spec) => [spec.id, spec]),
);

/** The named or filler script of `id`; `undefined` for any id the corpus does not hold. */
export function scriptSpecOf(id: string): ScriptSpec | undefined {
  return SPECS_BY_ID.get(id);
}
