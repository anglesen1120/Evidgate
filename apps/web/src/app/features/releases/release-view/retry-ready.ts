import { computed, type Signal } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { map, of, startWith, timer } from 'rxjs';

import type { ApiError } from '../../../core/http/api-error';
import { clampTimerDelay } from '../../../shared/time/timer-delay';

/** True once a refusal's `Retry-After` has passed; needs an injection context. */
export function retryReady(error: Signal<ApiError | null>): Signal<boolean> {
  const waited = rxResource({
    params: () => error(),
    stream: ({ params }) =>
      params?.retryAfterSeconds && params.retryAfterSeconds > 0
        ? timer(clampTimerDelay(params.retryAfterSeconds * 1000)).pipe(
            map(() => true),
            startWith(false),
          )
        : of(true),
  });
  return computed(() => waited.value() === true);
}
