// What the publish form holds and what the server takes. The rules mirror the server's, so a value it
// would refuse is named at its field before anything is sent.

import { limitOf } from './plan-limits';
import type { PlanRevision } from './plan-wire';

export interface PlanDraft {
  /** Typed only for a new plan; a revision keeps its plan's code. */
  readonly code: string;
  readonly label: string;
  readonly results: string;
  readonly aiCredit: string;
}

export type DraftField = keyof PlanDraft;

export const EMPTY_DRAFT: PlanDraft = { code: '', label: '', results: '', aiCredit: '' };

export const LABEL_MAX = 120;
export const LIMIT_MAX = 1_000_000_000_000_000;
const CODE = /^[a-z][a-z0-9-]{0,62}$/;

export function draftOf(plan: PlanRevision): PlanDraft {
  const typed = (metric: 'results' | 'ai_credit'): string => String(limitOf(plan, metric) ?? '');
  return {
    code: plan.code,
    label: plan.label,
    results: typed('results'),
    aiCredit: typed('ai_credit'),
  };
}

export function codeProblem(code: string, taken: boolean): string | null {
  if (!CODE.test(code)) {
    return $localize`:@@console.plans.error-code:Start with a lowercase letter, then use lowercase letters, digits or -, at most 63 characters.`;
  }
  return taken
    ? $localize`:@@console.plans.error-code-taken:This code is already in the catalog. Choose it in the Plan list to publish a revision.`
    : null;
}

export function labelProblem(label: string): string | null {
  const length = label.trim().length;
  return length === 0 || length > LABEL_MAX
    ? $localize`:@@console.plans.error-label:Enter a name of 1 to 120 characters.`
    : null;
}

export function limitProblem(typed: string): string | null {
  return /^\d+$/.test(typed) && Number(typed) <= LIMIT_MAX
    ? null
    : $localize`:@@console.plans.error-limit:Enter a whole number from 0 to 1,000,000,000,000,000. Nothing was saved.`;
}

/** The whole body of a publish: a revision states both limits. */
export function planBody(draft: PlanDraft): object {
  return {
    label: draft.label.trim(),
    limits: [
      { metric: 'results', unit: 'result', period: 'month', limit: Number(draft.results) },
      { metric: 'ai_credit', unit: 'micro_credit', period: 'month', limit: Number(draft.aiCredit) },
    ],
  };
}
