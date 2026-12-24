// The TypeScript parser and scanner take exponential or quadratic time on some short inputs, in
// more places than a token pre-scan can list. V8's execution watchdog stops any of them.
import vm from 'node:vm';

/** An emitted script lints in milliseconds; this leaves room for a loaded machine. */
export const LINT_BUDGET_MS = 30_000;

// A constant: the watchdog can only be armed around a `vm` script, and this one calls us back.
const call = new vm.Script('work()');

/**
 * Runs `work` and throws once it has run longer than the budget. The termination skips every
 * `catch` and `finally` inside `work`, so the caller resets whatever `work` shared.
 */
export function withinBudget<T>(work: () => T, budgetMs: number = LINT_BUDGET_MS): T {
  return call.runInNewContext({ work }, { timeout: budgetMs }) as T;
}
