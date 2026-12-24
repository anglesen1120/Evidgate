// The entry under a failed result: its checking line is a status, and a failed connection read is
// announced with the shared inline error, using the Retry-After panel while the wait holds.
import {
  ApplicationRef,
  ChangeDetectionStrategy,
  Component,
  computed,
  provideZonelessChangeDetection,
  signal,
} from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { ApiRequestError, type ApiError } from '../../core/http/api-error';
import { SessionStore } from '../../core/session/session.store';
import {
  TrackerDataService,
  type TrackerConnectionDto,
} from '../../core/data/tracker-data.service';
import { NarrowMutationPolicy } from '../ui/narrow/narrow-mutation-policy';
import { FilingAvailabilityStore } from './filing-availability.store';
import { FilingEntryComponent } from './filing-entry.component';

@Component({
  imports: [FilingEntryComponent],
  template: `<app-filing-entry />`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
class Host {}

function failure(over: Partial<ApiError>): ApiRequestError {
  return new ApiRequestError({
    kind: 'network',
    status: 0,
    code: 'x',
    message: 'm',
    requestId: 'req-1',
    retryable: true,
    details: [],
    retryAfterSeconds: null,
    ...over,
  });
}

function setup(list: TrackerDataService['listConnections']) {
  const listed = vi.fn(list);
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideRouter([]),
      FilingAvailabilityStore,
      { provide: TrackerDataService, useValue: { listConnections: listed } },
      {
        provide: SessionStore,
        useValue: {
          has: (code: string) => ['tracker:create_issue', 'project:read'].includes(code),
          currentProject: signal({ id: 'p1' }),
          currentOrg: signal({ id: 'o1' }),
          onSessionEnd: () => () => undefined,
        },
      },
      {
        provide: NarrowMutationPolicy,
        useValue: {
          allowsMutation: () => true,
          canMutate: computed(() => true),
          narrow: computed(() => false),
        },
      },
    ],
  });
  const store = TestBed.inject(FilingAvailabilityStore);
  const fixture = TestBed.createComponent(Host);
  fixture.detectChanges();
  return { fixture, store, listed, root: fixture.nativeElement as HTMLElement };
}

async function settle(): Promise<void> {
  for (let turn = 0; turn < 4; turn += 1) {
    await TestBed.inject(ApplicationRef).whenStable();
    await Promise.resolve();
  }
}

describe('FilingEntryComponent', () => {
  afterEach(() => {
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  it('shows the checking line as a status', () => {
    const pending = new Promise<{ items: TrackerConnectionDto[] }>(() => undefined);
    const { root } = setup(() => pending);
    const checking = root.querySelector('[data-filing-checking]');
    expect(checking?.getAttribute('role')).toBe('status');
    expect(checking?.textContent).toContain('Checking tracker connections');
  });

  it('announces a failed connection read and offers the retry again', async () => {
    const { fixture, store, listed, root } = setup(() =>
      Promise.reject(failure({ kind: 'unavailable', status: 503 })),
    );
    store.reload();
    await settle();
    fixture.detectChanges();
    const failed = root.querySelector('[data-filing-check-failed]');
    expect(failed?.querySelector('[role="alert"]')?.textContent).toContain(
      'Could not check tracker connections.',
    );
    const retry = failed?.querySelector<HTMLButtonElement>('button');
    expect(retry?.disabled).toBe(false);
    expect(retry?.textContent).toContain('Try again');
    expect(failed?.querySelector('app-retry-after')).toBeNull();
    retry?.click();
    await settle();
    expect(listed).toHaveBeenCalledTimes(2);
  });

  it('uses Retry-After for a wait and enables the retry once it has passed', async () => {
    vi.useFakeTimers();
    const { fixture, store, root } = setup(() =>
      Promise.reject(failure({ kind: 'rate_limited', status: 429, retryAfterSeconds: 30 })),
    );
    store.reload();
    await vi.advanceTimersByTimeAsync(0);
    fixture.detectChanges();
    const failed = root.querySelector('[data-filing-check-failed]');
    expect(failed?.querySelector('app-retry-after')).not.toBeNull();
    expect(failed?.querySelector('[role="alert"]')?.textContent).toContain(
      'Could not check tracker connections.',
    );
    const retry = failed?.querySelector<HTMLButtonElement>('app-retry-after button');
    expect(retry?.disabled).toBe(true);
    await vi.advanceTimersByTimeAsync(30_000);
    fixture.detectChanges();
    expect(retry?.disabled).toBe(false);
    expect(retry?.textContent).toContain('Retry');
  });
});
