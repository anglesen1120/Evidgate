// Stops a shard's process group when its run is canceled (polled) or it runs past its time
// limit (a monotonic watchdog). A failed, slow or refused poll never stops the tests: only a
// literal `canceled` run_state or the deadline does. Every dependency (clock, timers, random,
// fetch) is injectable so both paths are tested without real time or a network.
import { ExchangeAuthError } from '../auth/exchange.js';
import { boundedResponse, readBoundedText } from '../boundedResponse.js';
import { deferred } from '../deferred.js';
import { retryAfter } from '../sender.js';

export type GuardStopReason = 'canceled' | 'shard_timeout';

/** A pending timer; opaque to the guard so a fake clock and Node's `setTimeout` both fit. */
export type GuardTimer = unknown;
export type GuardSetTimer = (fn: () => void, ms: number) => GuardTimer;
export type GuardClearTimer = (handle: GuardTimer) => void;

/** Optional deterministic seams a spec injects through the command context's `deps`. */
export interface GuardSeams {
  readonly setTimer?: GuardSetTimer;
  readonly clearTimer?: GuardClearTimer;
  readonly pollIntervalMs?: number;
  readonly requestTimeoutMs?: number;
}

export interface GuardOptions {
  readonly runId: string;
  readonly apiUrl: string;
  /** The CI token, read per poll so an expired token is replaced by the normal cache path. */
  readonly token: (signal: AbortSignal) => Promise<string>;
  /** `shard_plan.shard_max_duration`, in seconds; absent means no limit. */
  readonly limitSeconds?: number;
  /** Called at most once, with the reason the shard must stop. */
  readonly onStop: (reason: GuardStopReason) => void;
  /** One fixed line when polling is refused (401/403); the shard keeps running. */
  readonly onNotice?: (line: string) => void;
  readonly fetch?: typeof fetch;
  /** Monotonic milliseconds; the watchdog's deadline never follows a wall-clock jump. */
  readonly now?: () => number;
  readonly random?: () => number;
  readonly setTimer?: GuardSetTimer;
  readonly clearTimer?: GuardClearTimer;
  readonly pollIntervalMs?: number;
  readonly requestTimeoutMs?: number;
}

export interface Guard {
  /** Ends polling and the watchdog without calling `onStop`. */
  readonly stop: () => void;
}

export const defaultPollIntervalMs = 10_000;
const pollJitter = 0.2;
const maxBackoffMs = 60_000;
const maxRetryAfterMs = 60_000;
const requestTimeoutMs = 15_000;
const decisionReadCap = 64 * 1024;
const unauthorizedNotice =
  'evidgate: warning: the run decision poll was refused (HTTP 401/403); ' +
  'cancellation polling stopped and the shard keeps running\n';

type PollOutcome =
  | { readonly kind: 'canceled' }
  | { readonly kind: 'ok' }
  | { readonly kind: 'unauthorized' }
  | { readonly kind: 'failed'; readonly retryAfterMs?: number };

interface GuardState {
  ended: boolean;
  fired: boolean;
  watchdog: GuardTimer;
  pollTimer: GuardTimer;
  request: AbortController | undefined;
  wake: (() => void) | undefined;
  readonly abort: AbortController;
}

interface GuardRuntime {
  readonly options: GuardOptions;
  readonly state: GuardState;
  readonly setTimer: GuardSetTimer;
  readonly clearTimer: GuardClearTimer;
  readonly fetch: typeof fetch;
  readonly now: () => number;
  readonly random: () => number;
  readonly intervalMs: number;
  readonly requestTimeoutMs: number;
  readonly decisionUrl: string;
}

function stopGuard(runtime: GuardRuntime): void {
  const { state, clearTimer } = runtime;
  if (state.ended) return;
  state.ended = true;
  if (state.watchdog !== undefined) clearTimer(state.watchdog);
  if (state.pollTimer !== undefined) clearTimer(state.pollTimer);
  state.watchdog = undefined;
  state.pollTimer = undefined;
  state.wake?.();
  state.wake = undefined;
  state.request?.abort();
  state.abort.abort();
}

function fireGuard(runtime: GuardRuntime, reason: GuardStopReason): void {
  const { state, options } = runtime;
  if (state.fired || state.ended) return;
  state.fired = true;
  stopGuard(runtime);
  options.onStop(reason);
}

function armWatchdog(runtime: GuardRuntime, deadlineAt: number): void {
  const { state, setTimer, now } = runtime;
  if (state.ended || state.fired) return;
  const remaining = deadlineAt - now();
  if (remaining <= 0) {
    fireGuard(runtime, 'shard_timeout');
    return;
  }
  state.watchdog = setTimer(() => {
    state.watchdog = undefined;
    if (state.ended || state.fired) return;
    // A timer may fire early (or the machine may have slept); only the clock decides.
    const left = deadlineAt - now();
    if (left > 0) armWatchdog(runtime, deadlineAt);
    else fireGuard(runtime, 'shard_timeout');
  }, remaining);
}

function sleepFor(runtime: GuardRuntime, ms: number): Promise<boolean> {
  const { state, setTimer } = runtime;
  if (state.ended || state.fired) return Promise.resolve(false);
  const pending = deferred<boolean>();
  state.wake = () => pending.resolve(false);
  state.pollTimer = setTimer(() => {
    state.pollTimer = undefined;
    pending.resolve(true);
  }, ms);
  return pending.promise;
}

function isAuthRefusal(error: unknown): boolean {
  return error instanceof ExchangeAuthError && (error.status === 401 || error.status === 403);
}

async function cancelBody(response: Response): Promise<void> {
  await response.body?.cancel().catch(() => undefined);
}

async function readDecisionBody(response: Response): Promise<object | undefined> {
  try {
    const text = await readBoundedText(boundedResponse(response, decisionReadCap), decisionReadCap);
    const body: unknown = JSON.parse(text);
    return typeof body === 'object' && body !== null && !Array.isArray(body) ? body : undefined;
  } catch {
    return undefined;
  }
}

async function classifyResponse(response: Response): Promise<PollOutcome> {
  if (response.status === 401 || response.status === 403) {
    await cancelBody(response);
    return { kind: 'unauthorized' };
  }
  if (!response.ok) {
    await cancelBody(response);
    // Retry-After is honoured on every non-OK answer (429, 503 and any other refusal).
    const wait = retryAfter(response, Date.now(), { strict: true });
    return wait === undefined ? { kind: 'failed' } : { kind: 'failed', retryAfterMs: wait };
  }
  const body = await readDecisionBody(response);
  if (body === undefined) return { kind: 'failed' };
  const state = (body as Record<string, unknown>)['run_state'];
  // Only the literal `canceled` stops the child; anything else (absent included) does nothing.
  return state === 'canceled' ? { kind: 'canceled' } : { kind: 'ok' };
}

async function readState(runtime: GuardRuntime): Promise<PollOutcome> {
  const { options, state } = runtime;
  let token: string;
  try {
    token = await options.token(state.abort.signal);
  } catch (error) {
    // A token mint refused with 401/403 ends polling exactly like a refused poll.
    return isAuthRefusal(error) ? { kind: 'unauthorized' } : { kind: 'failed' };
  }
  if (state.ended || state.fired) return { kind: 'ok' };
  const attempt = new AbortController();
  state.request = attempt;
  const signal = AbortSignal.any([state.abort.signal, attempt.signal]);
  const timeout = runtime.setTimer(() => attempt.abort(), runtime.requestTimeoutMs);
  try {
    const response = await runtime.fetch(runtime.decisionUrl, {
      method: 'GET',
      headers: { Authorization: `Bearer ${token}`, Accept: 'application/json' },
      redirect: 'error',
      signal,
    });
    return await classifyResponse(response);
  } catch {
    // A broken, oversized, refused or aborted answer is a failed poll, never a stop.
    return { kind: 'failed' };
  } finally {
    runtime.clearTimer(timeout);
    state.request = undefined;
  }
}

function nextWait(
  outcome: PollOutcome,
  failures: number,
  runtime: GuardRuntime,
): { failures: number; waitMs: number } {
  const { intervalMs, random } = runtime;
  const scale = 1 - pollJitter + 2 * pollJitter * random();
  if (outcome.kind === 'ok') return { failures: 0, waitMs: intervalMs * scale };
  const next = failures + 1;
  const backoff = Math.min(intervalMs * 2 ** (next - 1), maxBackoffMs);
  let waitMs = backoff * scale;
  if (outcome.kind === 'failed' && outcome.retryAfterMs !== undefined) {
    waitMs = Math.max(waitMs, Math.min(outcome.retryAfterMs, maxRetryAfterMs));
  }
  return { failures: next, waitMs };
}

async function pollLoop(runtime: GuardRuntime): Promise<void> {
  const { options, state } = runtime;
  let failures = 0;
  for (;;) {
    if (state.ended || state.fired) return;
    const outcome = await readState(runtime);
    if (state.ended || state.fired) return;
    if (outcome.kind === 'canceled') {
      fireGuard(runtime, 'canceled');
      return;
    }
    if (outcome.kind === 'unauthorized') {
      options.onNotice?.(unauthorizedNotice);
      return;
    }
    const step = nextWait(outcome, failures, runtime);
    failures = step.failures;
    if (!(await sleepFor(runtime, step.waitMs))) return;
  }
}

export function startGuard(options: GuardOptions): Guard {
  const runtime: GuardRuntime = {
    options,
    state: {
      ended: false,
      fired: false,
      watchdog: undefined,
      pollTimer: undefined,
      request: undefined,
      wake: undefined,
      abort: new AbortController(),
    },
    setTimer: options.setTimer ?? ((fn, ms) => setTimeout(fn, ms)),
    clearTimer: options.clearTimer ?? ((handle) => clearTimeout(handle as NodeJS.Timeout)),
    fetch: options.fetch ?? fetch,
    now: options.now ?? (() => performance.now()),
    random: options.random ?? Math.random,
    intervalMs: options.pollIntervalMs ?? defaultPollIntervalMs,
    requestTimeoutMs: options.requestTimeoutMs ?? requestTimeoutMs,
    decisionUrl: `${options.apiUrl}/v1/runs/${encodeURIComponent(options.runId)}/decision`,
  };
  if (options.limitSeconds !== undefined) {
    armWatchdog(runtime, runtime.now() + options.limitSeconds * 1000);
  }
  void pollLoop(runtime);
  return { stop: () => stopGuard(runtime) };
}
