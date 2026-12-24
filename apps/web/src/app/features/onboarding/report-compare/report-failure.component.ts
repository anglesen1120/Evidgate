// A read the step cannot show: refused, missing, throttled or unavailable, each in its own words.

import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';

import type { ApiError } from '../../../core/http/api-error';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import {
  ErrorPatternComponent,
  ForbiddenPatternComponent,
  NotFoundPatternComponent,
  patternForError,
} from '../../../shared/ui/states';

@Component({
  selector: 'app-report-failure',
  imports: [
    RetryAfterComponent,
    ErrorPatternComponent,
    ForbiddenPatternComponent,
    NotFoundPatternComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    @switch (pattern()) {
      @case ('forbidden') {
        <app-forbidden-pattern />
      }
      @case ('not_found') {
        <app-not-found-pattern />
      }
      @case ('wait') {
        <app-retry-after
          [kind]="error().kind === 'unavailable' ? 'unavailable' : 'rate_limited'"
          [retryAfterSeconds]="error().retryAfterSeconds"
          [retryEligible]="!waiting()"
          [code]="error().code"
          [requestId]="error().requestId"
          (retry)="retry.emit()"
        />
      }
      @default {
        <app-error-pattern
          [error]="error()"
          [headingLevel]="3"
          [retryDisabled]="waiting()"
          (retry)="retry.emit()"
        />
      }
    }
  `,
})
export class ReportFailureComponent {
  readonly error = input.required<ApiError>();
  /** The server's wait is still running. */
  readonly waiting = input(false);
  readonly retry = output<void>();

  protected readonly pattern = computed(() => {
    const kind = this.error().kind;
    return kind === 'rate_limited' || kind === 'unavailable'
      ? 'wait'
      : patternForError(this.error());
  });
}
