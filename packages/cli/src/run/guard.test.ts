// The guard's two stop reasons and its failure tolerance, driven by a fake schedule and
// scripted fetch answers: only `run_state: canceled` and the monotonic deadline stop a shard.
import { describe, expect, it } from 'vitest';

import { ExchangeAuthError } from '../auth/exchange.js';

import { FakeSchedule, flushTurn } from './guard.testing.js';
import { startGuard, type GuardStopReason } from './guard.js';

const runId = '3f1c2b4a-5d6e-4f70-8192-a3b4c5d6e7f8';
const apiUrl = 'http://127.0.0.1:8080';

interface Call {
  readonly url: string;
  readonly init: RequestInit | undefined;
}

type Scripted =
  | { readonly kind: 'status'; readonly status: number; readonly retryAfter?: string }
  | { readonly kind: 'throw' }
  | { readonly kind: 'timeout' }
  | { readonly kind: 'text'; readonly text: string }
  | { readonly kind: 'json'; readonly value: unknown };

function fetchUrl(input: Parameters<typeof fetch>[0]): string {
  if (typeof input === 'string') return input;
  if (input instanceof URL) return input.href;
  return input.url;
}

function response(entry: Scripted): Response {
  if (entry.kind === 'status') {
    const headers = entry.retryAfter === undefined ? {} : { 'Retry-After': entry.retryAfter };
    return new Response('failure', { status: entry.status, headers });
  }
  if (entry.kind === 'text') return new Response(entry.text, { status: 200 });
  if (entry.kind === 'json') return new Response(JSON.stringify(entry.value), { status: 200 });
  return new Response('pending', { status: 200 });
}

/** A fetch double that walks through `script` and then repeats `fallback`. */
function scriptedFetch(
  script: Scripted[],
  calls: Call[],
  fallback: Scripted = { kind: 'json', value: { run_state: 'pending' } },
): typeof fetch {
  return async (input, init) => {
    calls.push({ url: fetchUrl(input), init });
    const entry = script.shift() ?? fallback;
    if (entry.kind === 'throw') throw new TypeError('network down');
    if (entry.kind === 'timeout') {
      return await new Promise<Response>((_, reject) => {
        init?.signal?.addEventListener('abort', () => {
          reject(new DOMException('aborted', 'AbortError'));
        });
      });
    }
    return response(entry);
  };
}

function guardOptions(
  schedule: FakeSchedule,
  fetchImpl: typeof fetch,
  stops: GuardStopReason[],
  extra: { limitSeconds?: number; notices?: string[]; token?: () => Promise<string> } = {},
) {
  return {
    runId,
    apiUrl,
    token: extra.token ?? (() => Promise.resolve('egt_guard_spec_token')),
    onStop: (reason: GuardStopReason) => stops.push(reason),
    onNotice: (line: string) => extra.notices?.push(line),
    fetch: fetchImpl,
    now: schedule.now,
    setTimer: schedule.setTimer,
    clearTimer: schedule.clearTimer,
    random: () => 0.5,
    ...(extra.limitSeconds === undefined ? {} : { limitSeconds: extra.limitSeconds }),
  };
}

describe('startGuard', () => {
  it('Guard_CanceledState_StopsOnceAndStopsPolling', async () => {
    const schedule = new FakeSchedule();
    const calls: Call[] = [];
    const stops: GuardStopReason[] = [];
    const fetchImpl = scriptedFetch([{ kind: 'json', value: { run_state: 'canceled' } }], calls);
    const guard = startGuard(guardOptions(schedule, fetchImpl, stops));
    await flushTurn();

    expect(stops).toEqual(['canceled']);
    expect(calls).toHaveLength(1);
    expect(calls[0]?.url).toBe(`${apiUrl}/v1/runs/${runId}/decision`);
    expect(calls[0]?.init?.method).toBe('GET');
    expect(new Headers(calls[0]?.init?.headers).get('authorization')).toBe(
      'Bearer egt_guard_spec_token',
    );
    expect(schedule.pending()).toBe(0);

    await schedule.advance(600_000);
    guard.stop();
    expect(calls).toHaveLength(1);
    expect(stops).toEqual(['canceled']);
  });

  it('Guard_TenFailedPolls_LetTheShardKeepRunning', async () => {
    const schedule = new FakeSchedule();
    const calls: Call[] = [];
    const stops: GuardStopReason[] = [];
    const failures: Scripted[] = [
      { kind: 'status', status: 500 },
      { kind: 'status', status: 503 },
      { kind: 'status', status: 429, retryAfter: '120' },
      { kind: 'timeout' },
      { kind: 'throw' },
      { kind: 'text', text: 'not json' },
      { kind: 'json', value: ['not', 'an', 'object'] },
      { kind: 'status', status: 408 },
      { kind: 'status', status: 502 },
      { kind: 'status', status: 429, retryAfter: '1' },
    ];
    const guard = startGuard(guardOptions(schedule, scriptedFetch(failures, calls), stops));
    for (let round = 0; round < 10; round++) {
      await schedule.advance(120_000);
    }

    expect(calls.length).toBeGreaterThanOrEqual(11);
    expect(stops).toEqual([]);
    guard.stop();
    expect(schedule.pending()).toBe(0);
  });

  it('Guard_UnauthorizedPoll_NoticesOnceAndDoesNotStopTheShard', async () => {
    for (const status of [401, 403]) {
      const schedule = new FakeSchedule();
      const calls: Call[] = [];
      const stops: GuardStopReason[] = [];
      const notices: string[] = [];
      const guard = startGuard(
        guardOptions(schedule, scriptedFetch([{ kind: 'status', status }], calls), stops, {
          notices,
        }),
      );
      await flushTurn();
      await schedule.advance(600_000);

      expect(calls).toHaveLength(1);
      expect(stops).toEqual([]);
      expect(notices).toHaveLength(1);
      expect(notices[0]).toContain('HTTP 401/403');
      expect(schedule.pending()).toBe(0);
      guard.stop();
    }
  });

  it.each([429, 503])('Guard_RetryAfterOn%s_IsHonouredUpToSixtySeconds', async (status) => {
    const schedule = new FakeSchedule();
    const calls: Call[] = [];
    const stops: GuardStopReason[] = [];
    const fetchImpl = scriptedFetch([{ kind: 'status', status, retryAfter: '120' }], calls, {
      kind: 'json',
      value: { run_state: 'pending' },
    });
    const guard = startGuard(guardOptions(schedule, fetchImpl, stops));
    await flushTurn();

    expect(calls).toHaveLength(1);
    expect(schedule.nextDeadline()).toBe(60_000);
    await schedule.advance(59_999);
    expect(calls).toHaveLength(1);
    await schedule.advance(1);
    expect(calls).toHaveLength(2);
    guard.stop();
  });

  it.each([401, 403])('Guard_TokenMintRefusedWith%s_NoticesOnceAndEndsPolling', async (status) => {
    const schedule = new FakeSchedule();
    const calls: Call[] = [];
    const stops: GuardStopReason[] = [];
    const notices: string[] = [];
    const guard = startGuard(
      guardOptions(schedule, scriptedFetch([], calls), stops, {
        notices,
        token: () =>
          Promise.reject(
            new ExchangeAuthError('the token exchange was refused', {
              code: 'auth_refused',
              status,
            }),
          ),
      }),
    );
    await flushTurn();
    await schedule.advance(600_000);

    expect(calls).toEqual([]);
    expect(stops).toEqual([]);
    expect(notices).toHaveLength(1);
    expect(notices[0]).toContain('HTTP 401/403');
    expect(schedule.pending()).toBe(0);
    guard.stop();
  });

  it('Guard_TimeLimit_FiresOnceAtTheDeadline', async () => {
    const schedule = new FakeSchedule();
    const calls: Call[] = [];
    const stops: GuardStopReason[] = [];
    const guard = startGuard(
      guardOptions(schedule, scriptedFetch([], calls), stops, { limitSeconds: 2 }),
    );
    await flushTurn();
    await schedule.advance(1_999);
    expect(stops).toEqual([]);

    await schedule.advance(1);
    expect(stops).toEqual(['shard_timeout']);
    expect(schedule.pending()).toBe(0);

    await schedule.advance(60_000);
    guard.stop();
    expect(stops).toEqual(['shard_timeout']);
  });

  it('Guard_EarlyWatchdogCallback_ReArmsUntilTheClockReachesTheDeadline', async () => {
    const schedule = new FakeSchedule();
    const calls: Call[] = [];
    const stops: GuardStopReason[] = [];
    let early: (() => void) | undefined;
    let captured = false;
    const base = guardOptions(schedule, scriptedFetch([], calls), stops, { limitSeconds: 2 });
    const guard = startGuard({
      ...base,
      setTimer: (fn, ms) => {
        if (!captured && ms === 2_000) {
          captured = true;
          early = fn;
        }
        return schedule.setTimer(fn, ms);
      },
    });
    await flushTurn();
    expect(early).toBeDefined();
    // The timer fires while the clock still reads zero: the guard re-arms, it does not stop.
    early?.();
    expect(stops).toEqual([]);
    await schedule.advance(1_999);
    expect(stops).toEqual([]);
    await schedule.advance(1);
    expect(stops).toEqual(['shard_timeout']);
    guard.stop();
  });

  it('Guard_AllPollsFail_WatchdogStillStopsTheShard', async () => {
    const schedule = new FakeSchedule();
    const calls: Call[] = [];
    const stops: GuardStopReason[] = [];
    const guard = startGuard(
      guardOptions(schedule, scriptedFetch([], calls, { kind: 'throw' }), stops, {
        limitSeconds: 2,
      }),
    );
    await flushTurn();
    await schedule.advance(2_000);

    expect(stops).toEqual(['shard_timeout']);
    expect(calls.length).toBeGreaterThanOrEqual(1);
    guard.stop();
  });

  it('Guard_StopWithoutAStopReason_NeverCallsOnStop', async () => {
    const schedule = new FakeSchedule();
    const calls: Call[] = [];
    const stops: GuardStopReason[] = [];
    const guard = startGuard(
      guardOptions(schedule, scriptedFetch([], calls), stops, { limitSeconds: 2 }),
    );
    await flushTurn();
    guard.stop();
    await schedule.advance(600_000);

    expect(stops).toEqual([]);
    expect(schedule.pending()).toBe(0);
  });
});
