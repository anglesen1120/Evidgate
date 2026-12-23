// A group that could not be read, or that this account may not open or change.

import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import type { ApiError } from '@web/core/http/api-error';
import { escapeFormatChars } from '@web/shared/ui/values/ref-name-display';

import { BannerComponent } from '../ui/banner.component';

@Component({
  selector: 'ops-load-failure',
  imports: [BannerComponent, HlmButton],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    @if (error().kind === 'forbidden') {
      <ops-banner [tone]="'destructive'" [heading]="refusedHeading" [takesFocus]="true">
        @if (context(); as context) {
          <p class="m-0 font-semibold">{{ context }}</p>
        }
        <p class="m-0" i18n="@@console.state.refused-body">
          You are signed in, but this operator account may not open or change this screen. Nothing
          was changed.
        </p>
        @if (requestId(); as id) {
          <p class="m-0 text-xs">
            <span i18n="@@console.revision.request">Request id</span>
            <code class="ms-(--eg-space-2)">{{ id }}</code>
          </p>
        }
        <button
          type="button"
          hlmBtn
          [variant]="'outline'"
          (click)="back.emit()"
          i18n="@@console.state.back"
        >
          Back to settings
        </button>
      </ops-banner>
    } @else {
      <ops-banner [tone]="'destructive'" [heading]="failedHeading" [takesFocus]="true">
        @if (context(); as context) {
          <p class="m-0 font-semibold">{{ context }}</p>
        }
        <p class="m-0" i18n="@@console.error.unavailable">
          The operator service is not available right now. Nothing was changed. Try again shortly.
        </p>
        @if (requestId(); as id) {
          <p class="m-0 text-xs">
            <span i18n="@@console.revision.request">Request id</span>
            <code class="ms-(--eg-space-2)">{{ id }}</code>
          </p>
        }
        <button
          type="button"
          hlmBtn
          [variant]="'outline'"
          (click)="retry.emit()"
          i18n="@@console.state.try-again"
        >
          Try again
        </button>
      </ops-banner>
    }
  `,
})
export class LoadFailureComponent {
  readonly error = input.required<ApiError>();
  /** Names the group when the screen shows more than one. */
  readonly context = input<string>();
  readonly retry = output<void>();
  readonly back = output<void>();

  protected readonly requestId = computed(() => {
    const id = this.error().requestId;
    return id === null ? null : escapeFormatChars(id);
  });
  protected readonly refusedHeading = $localize`:@@console.state.refused-title:The server refused this request`;
  protected readonly failedHeading = $localize`:@@console.state.failed-title:This screen could not be loaded`;
}
