// The stop signals of a running agent process: the first SIGINT or SIGTERM drains it, so no new job
// is claimed and the running one may finish; a second signal, or the timeout, aborts the job.
import type { Clock } from './clock.js';

export interface StopSignals {
  /** Aborted on the first signal: no new job is claimed. */
  readonly stop: AbortSignal;
  /** Aborted on a second signal or after the timeout: the running job must end now. */
  readonly abort: AbortSignal;
  dispose(): void;
}

export function stopSignals(
  host: NodeJS.EventEmitter,
  stopTimeoutMs: number,
  clock: Clock,
): StopSignals {
  const stop = new AbortController();
  const abort = new AbortController();
  const timer = new AbortController();
  let listening = true;

  const remove = (): void => {
    if (!listening) {
      return;
    }
    listening = false;
    host.removeListener('SIGINT', onSignal);
    host.removeListener('SIGTERM', onSignal);
    timer.abort();
  };
  const onSignal = (): void => {
    if (stop.signal.aborted) {
      abort.abort();
      remove();
      return;
    }
    stop.abort();
    void clock.sleep(stopTimeoutMs, timer.signal).then(
      () => {
        abort.abort();
        remove();
      },
      () => undefined,
    );
  };

  host.on('SIGINT', onSignal);
  host.on('SIGTERM', onSignal);
  return {
    stop: stop.signal,
    abort: abort.signal,
    dispose: remove,
  };
}
