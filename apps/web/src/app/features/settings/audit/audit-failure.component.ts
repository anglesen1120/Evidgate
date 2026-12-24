import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  input,
  output,
  signal,
  type Signal,
} from '@angular/core';
import type { ApiError } from '../../../core/http/api-error';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';

/** The shared Retry-After panel names the code and request id but not the server's message. */
export function retryAfterHidesMessage(failure: ApiError): boolean {
  return (
    failure.kind === 'rate_limited' ||
    (failure.kind === 'unavailable' && failure.retryAfterSeconds !== null)
  );
}

/** `false` while the latest failure's Retry-After runs. Call it in an injection context. */
export function retryAfterReady(failure: () => ApiError | null): Signal<boolean> {
  const ready = signal(true);
  effect((onCleanup) => {
    const seconds = failure()?.retryAfterSeconds;
    ready.set(seconds == null || seconds <= 0);
    if (seconds != null && seconds > 0) {
      const timer = setTimeout(() => ready.set(true), seconds * 1000);
      onCleanup(() => clearTimeout(timer));
    }
  });
  return ready;
}

/** One failed audit request: the shared error state, plus the message its Retry-After panel omits. */
@Component({
  selector: 'app-audit-failure',
  imports: [RequestStateComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    @if (hiddenMessage(); as message) {
      <p class="mb-2 text-sm wrap-anywhere">{{ message }}</p>
    }
    <app-request-state
      [status]="'error'"
      [error]="failure()"
      [retryEligible]="retryEligible() && failure().retryable"
      [retryBusy]="busy()"
      (retry)="retry.emit()"
    />
  `,
})
export class AuditFailureComponent {
  readonly failure = input.required<ApiError>();
  readonly retryEligible = input(false);
  readonly busy = input(false);
  readonly retry = output<void>();
  protected readonly hiddenMessage = computed(() =>
    retryAfterHidesMessage(this.failure()) ? this.failure().message : null,
  );
}
