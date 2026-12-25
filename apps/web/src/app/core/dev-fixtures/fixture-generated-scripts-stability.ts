// The one stability policy the generated-scripts fixture answers from: list, detail, stability-check
// and activate all read it, so they can never disagree about a script's signal or green streak.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { ScriptBuildDto, ScriptRunEvidenceDto, ScriptStabilitySignal } from '@evidgate/sdk';
import { digestOf } from './fixture-generated-scripts-corpus';

export interface StabilityComputation {
  readonly signal: ScriptStabilitySignal;
  readonly build?: ScriptBuildDto;
  readonly counted: readonly ScriptRunEvidenceDto[];
  /** Consecutive first-attempt greens of the newest build, newest first, stopping at a failure. */
  readonly greenStreak: number;
}

function buildKey(run: ScriptRunEvidenceDto): string | undefined {
  if (run.test_commit === undefined || run.environment_revision_id === undefined) return undefined;
  return `${run.test_commit}|${run.environment_revision_id}`;
}

/** Newest first; ties keep the earlier-listed run first so the result is stable. */
export function newestFirst(runs: readonly ScriptRunEvidenceDto[]): ScriptRunEvidenceDto[] {
  return [...runs].sort((left, right) => {
    if (left.finished_at === right.finished_at) return 0;
    return left.finished_at < right.finished_at ? 1 : -1;
  });
}

/**
 * The supplied signal: the newest build's last three counted runs decide stable/unstable, fewer
 * than three counted runs there is insufficient, none at all is no_evidence. Excluded runs never
 * count, whatever their outcome.
 */
export function stabilityOf(runs: readonly ScriptRunEvidenceDto[]): StabilityComputation {
  const counted = newestFirst(runs.filter((run) => run.outcome !== 'excluded'));
  const first = counted[0];
  if (first === undefined) {
    return { signal: 'no_evidence', counted, greenStreak: 0 };
  }
  const key = buildKey(first);
  const buildRuns = counted.filter((run) => buildKey(run) === key);
  const build =
    key === undefined
      ? undefined
      : {
          test_commit: first.test_commit ?? '',
          environment_revision_id: first.environment_revision_id ?? '',
          components_hash: digestOf(`components:${key}`),
          case_revision_id: digestOf(`case:${key}`),
        };
  let greenStreak = 0;
  for (const run of buildRuns) {
    if (run.outcome !== 'green') break;
    greenStreak++;
  }
  const newestThree = buildRuns.slice(0, 3);
  const signal: ScriptStabilitySignal =
    buildRuns.length < 3
      ? 'insufficient'
      : newestThree.every((run) => run.outcome === 'green')
        ? 'stable'
        : 'unstable';
  return {
    signal,
    ...(build === undefined ? {} : { build }),
    counted,
    greenStreak,
  };
}
