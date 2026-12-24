import {
  ChangeDetectionStrategy,
  Component,
  booleanAttribute,
  computed,
  input,
} from '@angular/core';
import type { ApiError } from '../../core/http/api-error';

/**
 * Request id of a refused settings mutation, for support. A rate limit or an outage already shows it
 * in the retry panel below the alert, so those render nothing unless `always` is set.
 */
@Component({
  selector: 'app-settings-request-id',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0 empty:hidden' },
  template: `
    @if (requestId(); as id) {
      <!-- A span, not <code>: inside an alert the only <code> is the server's error code. -->
      <span class="text-xs wrap-anywhere" data-request-id i18n="@@settings.error.request-id"
        >Request ID: <span class="font-mono">{{ id }}</span></span
      >
    }
  `,
})
export class SettingsRequestIdComponent {
  readonly error = input.required<Pick<ApiError, 'kind' | 'requestId'>>();
  readonly always = input(false, { transform: booleanAttribute });
  protected readonly requestId = computed(() => {
    const { kind, requestId } = this.error();
    if (this.always()) return requestId;
    return kind === 'rate_limited' || kind === 'unavailable' ? null : requestId;
  });
}
