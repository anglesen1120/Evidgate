import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { ApiError } from '../../core/http/api-error';
import { retryReadyFor } from './settings-retry-ready';

const limited: ApiError = {
  kind: 'rate_limited',
  status: 429,
  code: 'rate_limited',
  message: 'Wait',
  requestId: null,
  retryable: true,
  retryAfterSeconds: 60,
  details: [],
};

describe('retryReadyFor', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  function watch() {
    const error = signal<ApiError | null>(null);
    const ready = TestBed.runInInjectionContext(() => retryReadyFor(error));
    return (next: ApiError) => {
      error.set(next);
      TestBed.tick();
      return ready;
    };
  }

  it('is not ready until the Retry-After has run', () => {
    const ready = watch()(limited);
    expect(ready()).toBe(false);
    vi.advanceTimersByTime(59_999);
    expect(ready()).toBe(false);
    vi.advanceTimersByTime(1);
    expect(ready()).toBe(true);
  });

  it('keeps waiting when the Retry-After is longer than a timer can hold', () => {
    const ready = watch()({ ...limited, retryAfterSeconds: 3_000_000 });
    vi.advanceTimersByTime(60_000);
    expect(ready()).toBe(false);
  });
});
