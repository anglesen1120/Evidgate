// The words and numbers the plan screens put together from several server values.

import { inject, LOCALE_ID } from '@angular/core';
import { ExactNumberFormatter } from '@web/shared/ui/values/exact-number';

import { type Amount, binding, type Metric } from './plan-limits';
import type { UsageLine } from './plan-wire';

export const NOT_AVAILABLE = $localize`:@@console.plans.not-available:not available`;
export const NO_LIMIT = $localize`:@@console.plans.no-limit:no limit`;

export const METRIC_NAMES: Readonly<Record<Metric, string>> = {
  results: $localize`:@@console.plans.metric-results:Results`,
  ai_credit: $localize`:@@console.plans.metric-ai-credit:AI credit (micro-units)`,
};

/** Call in an injection context: numbers follow the bundle's locale. */
export function planNumbers() {
  const formatter = new ExactNumberFormatter(inject(LOCALE_ID));
  const amount = (value: Amount): string => {
    if (value === 'unlimited') return NO_LIMIT;
    if (value === 'unavailable') return NOT_AVAILABLE;
    return formatter.format(value) ?? NOT_AVAILABLE;
  };
  /** The ceiling in force and which side sets it. */
  const limitInForce = (line: UsageLine | undefined): string => {
    if (!line) return NOT_AVAILABLE;
    const plan = amount(line.planLimit ?? 'unlimited');
    const own = amount(line.ownCap ?? 'unlimited');
    switch (binding(line)) {
      case 'none':
        return NO_LIMIT;
      case 'plan':
        return line.ownCap === null
          ? $localize`:@@console.plans.binding-plan:${plan}:plan: (the plan's limit)`
          : $localize`:@@console.plans.binding-plan-under-cap:${plan}:plan: (the plan's limit; the organization's own cap is ${own}:own:)`;
      case 'own':
        return line.planLimit === null
          ? $localize`:@@console.plans.binding-own:${own}:own: (the organization's own cap; the plan sets no limit)`
          : $localize`:@@console.plans.binding-own-under-plan:${own}:own: (the organization's own cap; the plan allows ${plan}:plan:)`;
      case 'equal':
        return $localize`:@@console.plans.binding-equal:${plan}:plan: (the plan's limit and the organization's own cap are the same)`;
    }
  };
  return { amount, limitInForce };
}
