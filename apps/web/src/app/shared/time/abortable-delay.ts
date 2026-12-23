import { clampTimerDelay } from './timer-delay';

/**
 * Waits for `ms`, or until `signal` aborts. Resolves true when the time passed and false when the
 * wait was abandoned, so a polling loop can stop without catching anything.
 */
export function abortableDelay(ms: number, signal: AbortSignal): Promise<boolean> {
  if (signal.aborted) return Promise.resolve(false);
  // The project's TS lib is ES2022, so the executor form returns the resolvers.
  let resolve!: (value: boolean) => void;
  const promise = new Promise<boolean>((done) => {
    resolve = done;
  });
  const timer = setTimeout(() => {
    signal.removeEventListener('abort', onAbort);
    resolve(true);
  }, clampTimerDelay(ms));
  function onAbort(): void {
    clearTimeout(timer);
    resolve(false);
  }
  signal.addEventListener('abort', onAbort, { once: true });
  return promise;
}
