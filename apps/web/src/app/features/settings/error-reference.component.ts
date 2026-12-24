import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { ApiError } from '../../core/http/api-error';
import { SettingsRequestIdComponent } from './settings-request-id.component';

/**
 * What a settings refusal carries for the person who has to act on it: the server's `Retry-After`
 * interval and request id. Both are omitted when the answer did not supply them.
 */
@Component({
  selector: 'app-error-reference',
  imports: [SettingsRequestIdComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-1 text-sm empty:hidden' },
  template: `
    @if (seconds() !== null) {
      <p class="m-0" data-error-retry-after>
        <span i18n="@@shared.retry-after.interval">Retry after: {{ seconds() }} s</span>
      </p>
    }
    @if (error(); as refusal) {
      <app-settings-request-id [error]="refusal" always />
    }
  `,
})
export class ErrorReferenceComponent {
  readonly error = input.required<ApiError | null>();
  protected readonly seconds = computed(() => {
    const value = this.error()?.retryAfterSeconds ?? null;
    return value !== null && Number.isFinite(value) && value > 0 ? value : null;
  });
}
