// Bounded settling for results that arrive after the page reports itself loaded (a click that
// fetches, then renders). `networkidle` returns at once for an already loaded document, so a
// one-shot count would judge such a page too early; these helpers poll until the answer is
// final or a short window ends, never beyond the session's remaining seconds budget.
import { resolveTarget, type Resolution } from './locators.js';
import type { ExplorationSession, Locator } from './types.js';

export const SETTLE_MS = 1500;
const SETTLE_POLL_MS = 100;

/**
 * Calls `probe` until `done` accepts its value or the settle window ends, and returns the
 * last value either way. The first probe is immediate, so a page that is already final
 * costs nothing. Callers run it inside the session deadline, which bounds a hung probe.
 */
export async function settleUntil<T>(
  session: ExplorationSession,
  probe: () => Promise<T>,
  done: (value: T) => boolean,
): Promise<T> {
  const until = Date.now() + Math.min(SETTLE_MS, session.remainingMs());
  for (;;) {
    const value = await probe();
    if (done(value) || Date.now() >= until) {
      return value;
    }
    await new Promise<void>((resolve) => setTimeout(resolve, SETTLE_POLL_MS));
  }
}

/** `resolveTarget`, retried while nothing (or only a hidden element) matches yet. */
export function settleResolve(
  session: ExplorationSession,
  groups: readonly (readonly Locator[])[],
): Promise<Resolution> {
  return settleUntil(
    session,
    () => resolveTarget(session.page, groups),
    (resolution) =>
      resolution.kind === 'found' ||
      (resolution.reason !== 'no_candidate' && resolution.reason !== 'pre_check_failed'),
  );
}
