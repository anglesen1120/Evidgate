// The facts the next AI action is scoped by. A value the server has not supplied says so; it is
// never shown as zero.
import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { HlmCardImports } from '@evidgate/ui/card';

import { creditDecimal } from '../../../shared/ui/authoring/credit-amount';
import { UNAVAILABLE_TEXT } from './generation-messages';
import { GenerationFlowStore } from './generation-flow.store';

@Component({
  selector: 'app-generation-scope',
  imports: [HlmCardImports],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <section hlmCard class="min-w-0" aria-labelledby="generation-scope-title">
      <div hlmCardHeader>
        <h2
          hlmCardTitle
          id="generation-scope-title"
          [size]="'subsection'"
          i18n="@@authoring.generation.scope-title"
        >
          Scope
        </h2>
      </div>
      <div hlmCardContent class="grid min-w-0 gap-(--eg-space-3) text-sm wrap-anywhere">
        <dl class="m-0 grid min-w-0 gap-(--eg-space-3)">
          <div>
            <dt class="text-muted-foreground" i18n="@@authoring.generation.scope-project">
              Project
            </dt>
            <dd class="m-0 font-semibold">
              <bdi>{{ projectName() }}</bdi>
            </dd>
          </div>
          <div>
            <dt class="text-muted-foreground" i18n="@@authoring.generation.scope-settings">
              Settings version
            </dt>
            <dd class="m-0 font-semibold">{{ settingsVersion() ?? unavailable() }}</dd>
          </div>
          <div data-scope-estimate>
            <dt class="text-muted-foreground" i18n="@@authoring.generation.scope-estimate">
              Estimated AI credits
            </dt>
            <dd class="m-0 font-semibold">{{ cost() }}</dd>
          </div>
          <div data-scope-balance>
            <dt class="text-muted-foreground" i18n="@@authoring.generation.scope-balance">
              AI credit balance
            </dt>
            <dd class="m-0 font-semibold">{{ balance() }}</dd>
          </div>
        </dl>
        <p class="m-0 text-muted-foreground" i18n="@@authoring.generation.scope-note">
          AI credits are not money. No price is shown.
        </p>
      </div>
    </section>
  `,
})
export class GenerationScopeComponent {
  private readonly flow = inject(GenerationFlowStore);

  readonly projectName = input.required<string>();
  readonly settingsVersion = input.required<number | null>();

  protected readonly unavailable = computed(() => UNAVAILABLE_TEXT[this.flow.locale()]);
  protected readonly cost = computed(() => {
    const micro = this.flow.costMicro();
    return micro === null ? this.unavailable() : creditDecimal(micro);
  });
  protected readonly balance = computed(() => {
    const micro = this.flow.estimateForInput()?.credits_available_micro;
    return micro === null || micro === undefined ? this.unavailable() : creditDecimal(micro);
  });
}
