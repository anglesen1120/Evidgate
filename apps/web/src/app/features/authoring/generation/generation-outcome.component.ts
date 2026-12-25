// A run that ended without output: the raw outcome code, its sentence, and a retry that can only
// open a new credit estimate. Nothing is retried automatically.
import { ChangeDetectionStrategy, Component, computed, inject, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import type { GenerationDetailDto } from '@evidgate/sdk';
import { HlmAlert, HlmAlertDescription } from '@evidgate/ui/alert';
import { HlmButton } from '@evidgate/ui/button';
import { HlmIcon, type HlmIconName } from '@evidgate/ui/icon';

import { GenerationFlowStore } from './generation-flow.store';
import { outcomeText, runErrorText, UNAVAILABLE_TEXT } from './generation-messages';

@Component({
  selector: 'app-generation-outcome',
  imports: [RouterLink, HlmAlert, HlmAlertDescription, HlmButton, HlmIcon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-4)' },
  template: `
    <div
      hlmAlert
      class="min-w-0 wrap-anywhere"
      data-generation-outcome
      [attr.data-state]="detail().state"
    >
      <hlm-icon [name]="icon()" />
      <p hlmAlertDescription class="m-0" data-outcome-sentence>{{ sentence() }}</p>
    </div>
    <dl class="m-0 grid min-w-0 gap-(--eg-space-3) text-sm sm:grid-cols-2 wrap-anywhere">
      <div>
        <dt class="text-muted-foreground" i18n="@@authoring.generation.outcome-code">
          Outcome code
        </dt>
        <dd class="m-0">
          <code data-outcome-code
            ><bdi>{{ detail().outcome_code ?? unavailable() }}</bdi></code
          >
        </dd>
      </div>
      @if (detail().error?.code; as code) {
        <div>
          <dt class="text-muted-foreground" i18n="@@authoring.generation.error-code">
            Error code (server text)
          </dt>
          <dd class="m-0 grid gap-(--eg-space-1)">
            <span data-outcome-error-sentence>{{ errorSentence(code) }}</span>
            <code data-outcome-error
              ><bdi>{{ code }}</bdi></code
            >
          </dd>
        </div>
      }
    </dl>
    <div class="flex min-w-0 flex-wrap gap-(--eg-space-3)">
      @if (canRetry()) {
        <button
          hlmBtn
          type="button"
          class="min-h-(--eg-control-touch)"
          data-generation-retry
          (click)="retry.emit()"
          i18n="@@authoring.generation.retry-preflight"
        >
          Check the estimate again
        </button>
      }
      <a
        hlmBtn
        [variant]="'outline'"
        class="min-h-(--eg-control-touch)"
        [routerLink]="manualRoute()"
        data-generation-manual
        i18n="@@authoring.generation.manual-authoring"
        >Manual authoring</a
      >
    </div>
  `,
})
export class GenerationOutcomeComponent {
  private readonly flow = inject(GenerationFlowStore);

  readonly detail = input.required<GenerationDetailDto>();
  readonly manualRoute = input.required<readonly string[]>();
  readonly canRetry = input.required<boolean>();
  readonly retry = output<void>();

  protected readonly unavailable = computed(() => UNAVAILABLE_TEXT[this.flow.locale()]);
  protected readonly icon = computed<HlmIconName>(() => {
    switch (this.detail().state) {
      case 'failed':
        return 'lucideOctagonX';
      case 'blocked':
        return 'lucideTriangleAlert';
      default:
        return 'lucideInfo';
    }
  });
  protected readonly sentence = computed(() =>
    outcomeText(this.detail().outcome_code, this.flow.locale()),
  );
  protected readonly errorSentence = (code: string): string =>
    runErrorText(code, this.flow.locale());
}
