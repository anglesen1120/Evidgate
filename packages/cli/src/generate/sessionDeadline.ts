// The wall-clock deadline of one exploration session and the fixed-text errors it raises.
// Playwright calls on a busy or hung page have no useful timeout of their own, so every
// unbounded piece of work (seed, navigation, binding of one step) runs inside `run`.
import { CliError } from '../errors.js';
import type { ExplorationCaps } from './types.js';

export function capError(cap: keyof ExplorationCaps): CliError {
  return new CliError(`exploration exceeded its ${cap} cap`, { code: 'exploration_failed' });
}

/** Raw Playwright errors carry locator names and element markup; only this text leaves. */
export function asCliError(error: unknown): CliError {
  return error instanceof CliError
    ? error
    : new CliError('the exploration could not continue', { code: 'exploration_failed' });
}

export interface Deadline {
  /** Budget left in ms, at least 1 so it is always a valid Playwright timeout. */
  remainingMs(): number;
  /**
   * Runs `work` unless the cap has already passed; rejects with the seconds cap error the
   * moment it passes while `work` is still pending, after starting `onExpire` (which closes
   * the browser so the abandoned work cannot keep a hung page alive).
   */
  run<T>(work: () => Promise<T>): Promise<T>;
}

export function createDeadline(
  startedAt: number,
  seconds: number,
  onExpire: () => Promise<void>,
): Deadline {
  const leftMs = (): number => seconds * 1000 - (Date.now() - startedAt);
  return {
    remainingMs: () => Math.max(1, leftMs()),
    run<T>(work: () => Promise<T>): Promise<T> {
      const left = leftMs();
      if (left <= 0) {
        void onExpire();
        return Promise.reject(capError('seconds'));
      }
      return new Promise<T>((resolve, reject) => {
        const timer = setTimeout(() => {
          reject(capError('seconds'));
          void onExpire();
        }, left);
        (async () => work())().then(
          (value) => {
            clearTimeout(timer);
            resolve(value);
          },
          (error: unknown) => {
            clearTimeout(timer);
            reject(error instanceof Error ? error : asCliError(error));
          },
        );
      });
    },
  };
}
