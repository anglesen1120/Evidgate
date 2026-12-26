// What the tracker filing fixture needs to know about one manual result: whether it is a failed
// latest result and the case text a preview is written from. Reads the live scenario state, so a
// result recorded after a failed one makes the failed one superseded.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { ManualRunState } from './fixture-manual-run-state';

export type ManualResultStanding = 'failed_latest' | 'failed_superseded' | 'not_failed';

export interface ManualResultStep {
  readonly action: string;
  readonly expected: string;
  readonly data: string | null;
}

export interface ManualResultFacts {
  readonly standing: ManualResultStanding;
  readonly runId: string;
  readonly runName: string;
  readonly buildLabel: string;
  readonly caseCode: string;
  readonly caseTitle: string;
  readonly steps: readonly ManualResultStep[];
  readonly note: string | null;
}

function text(value: unknown): string | null {
  return typeof value === 'string' && value !== '' ? value : null;
}

function stepsOf(content: Readonly<Record<string, unknown>>): ManualResultStep[] {
  const document = content['steps'];
  if (typeof document !== 'object' || document === null) return [];
  const raw: unknown = Object.fromEntries(Object.entries(document))['steps'];
  if (!Array.isArray(raw)) return [];
  const steps: ManualResultStep[] = [];
  for (const item of raw as readonly unknown[]) {
    if (typeof item !== 'object' || item === null) continue;
    const step = Object.fromEntries(Object.entries(item));
    const action = text(step['action']);
    if (action === null) continue;
    steps.push({ action, expected: text(step['expected']) ?? '', data: text(step['data']) });
  }
  return steps;
}

/** The facts of the result with this id, or null when no seeded or recorded result has it. */
export function manualResultFacts(
  state: ManualRunState,
  resultId: string,
): ManualResultFacts | null {
  for (const run of state.runs) {
    for (const runCase of run.cases) {
      const result = runCase.history.find((candidate) => candidate.result_id === resultId);
      if (result === undefined) continue;
      const standing: ManualResultStanding =
        result.status !== 'failed'
          ? 'not_failed'
          : runCase.result?.result_id === resultId
            ? 'failed_latest'
            : 'failed_superseded';
      return {
        standing,
        runId: run.runId,
        runName: run.name,
        buildLabel: run.buildLabel,
        caseCode: text(runCase.content['code']) ?? `MR-${runCase.position}`,
        caseTitle: text(runCase.content['title']) ?? 'Untitled case',
        steps: stepsOf(runCase.content),
        note: result.note,
      };
    }
  }
  return null;
}
