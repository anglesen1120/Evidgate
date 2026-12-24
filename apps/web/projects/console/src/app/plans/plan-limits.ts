// What a plan limit and an organization's own cap leave this month. The stricter of the two applies;
// a missing one does not limit, and a metric the server did not send is unknown, never zero.

import type { PlanRevision, UsageLine } from './plan-wire';

export const METRICS = ['results', 'ai_credit'] as const;
export type Metric = (typeof METRICS)[number];

export type Amount = number | 'unlimited' | 'unavailable';

/** Which side sets the ceiling in force. */
export type Binding = 'none' | 'plan' | 'own' | 'equal';

export const limitOf = (plan: Pick<PlanRevision, 'limits'>, metric: Metric): number | null =>
  plan.limits.find((entry) => entry.metric === metric)?.limit ?? null;

export const usageOf = (usage: readonly UsageLine[], metric: Metric): UsageLine | undefined =>
  usage.find((line) => line.metric === metric);

export function binding({ planLimit, ownCap }: UsageLine): Binding {
  if (planLimit === null) return ownCap === null ? 'none' : 'own';
  if (ownCap === null || planLimit < ownCap) return 'plan';
  return planLimit === ownCap ? 'equal' : 'own';
}

function ceiling(planLimit: number | null, ownCap: number | null): number | null {
  if (planLimit === null) return ownCap;
  return ownCap === null ? planLimit : Math.min(planLimit, ownCap);
}

function room(top: number | null, used: number): Amount {
  return top === null ? 'unlimited' : Math.max(0, top - used);
}

export function leftNow(line: UsageLine | undefined): Amount {
  return line ? room(ceiling(line.planLimit, line.ownCap), line.used) : 'unavailable';
}

/** The ceiling in force if `plan` applied now; the organization's own cap stays as it is. */
export function limitUnder(
  line: UsageLine | undefined,
  plan: PlanRevision,
  metric: Metric,
): Amount {
  const limit = limitOf(plan, metric);
  if (!line || limit === null) return 'unavailable';
  return line.ownCap === null ? limit : Math.min(limit, line.ownCap);
}

/** What would be left if `plan` applied now. */
export function leftUnder(line: UsageLine | undefined, plan: PlanRevision, metric: Metric): Amount {
  const limit = limitUnder(line, plan, metric);
  return line && typeof limit === 'number' ? room(limit, line.used) : 'unavailable';
}

/** True when `plan` would leave some metric with nothing, so new use of it is refused. */
export const leavesNothing = (usage: readonly UsageLine[], plan: PlanRevision): boolean =>
  METRICS.some((metric) => leftUnder(usageOf(usage, metric), plan, metric) === 0);

/**
 * True only when every metric can be compared, none grows and at least one shrinks; a limit where
 * the current plan has none counts as shrinking.
 */
export function smallerPlan(usage: readonly UsageLine[], next: PlanRevision): boolean {
  let shrinks = false;
  for (const metric of METRICS) {
    const line = usageOf(usage, metric);
    const limit = limitOf(next, metric);
    if (!line || limit === null) return false;
    const current = line.planLimit ?? Number.POSITIVE_INFINITY;
    if (limit > current) return false;
    shrinks ||= limit < current;
  }
  return shrinks;
}
