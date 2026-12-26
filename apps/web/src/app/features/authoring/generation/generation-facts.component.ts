// The facts of the current estimate, shared by the estimate step and its confirm dialog. A value
// the server has not supplied says so; no meter is drawn because no cap amount is supplied.
import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { HlmBadge } from '@evidgate/ui/badge';

import { creditDecimal } from '../../../shared/ui/authoring/credit-amount';
import { UNAVAILABLE_TEXT } from './generation-messages';
import { GenerationFlowStore } from './generation-flow.store';
import { DEFAULT_PROFILE_LABEL, profileLabel } from './generation-profile';

@Component({
  selector: 'app-generation-facts',
  imports: [HlmBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-4) wrap-anywhere' },
  template: `
    <div
      class="grid min-w-0 grid-cols-[repeat(auto-fit,minmax(min(100%,16rem),1fr))] gap-(--eg-space-3)"
    >
      <div class="grid content-start gap-(--eg-space-1) rounded-md bg-muted p-(--eg-space-4)">
        <p class="m-0 text-sm text-muted-foreground" i18n="@@authoring.generation.cost-label">
          Estimated AI credits, at most
        </p>
        <p
          class="m-0"
          [class]="
            flow.costMicro() === null ? 'text-sm text-muted-foreground' : 'text-xl font-semibold'
          "
          data-estimate-cost
        >
          {{ cost() }}
        </p>
      </div>
      <div
        class="grid content-start gap-(--eg-space-1) rounded-md bg-muted p-(--eg-space-4)"
        data-estimate-balance
      >
        <p class="m-0 text-sm text-muted-foreground" i18n="@@authoring.generation.scope-balance">
          AI credit balance
        </p>
        <p
          class="m-0"
          [class]="
            (flow.estimateForInput()?.credits_available_micro ?? null) === null
              ? 'text-sm text-muted-foreground'
              : 'text-xl font-semibold'
          "
        >
          {{ balance() }}
        </p>
      </div>
    </div>
    @if (flow.cacheHit()) {
      <p class="m-0 text-sm" data-estimate-reuse i18n="@@authoring.generation.cache-reuse">
        This input already has a validated result. Confirming reuses it at 0 AI credits, and it
        still needs your review.
      </p>
    }
    @if (flow.estimateForInput(); as estimate) {
      <ul class="m-0 grid list-none gap-(--eg-space-2) p-0 text-sm">
        <li class="flex min-w-0 flex-wrap items-center gap-(--eg-space-2)">
          <span hlmBadge [variant]="'outline'">{{ optIn() }}</span>
          <span i18n="@@authoring.generation.fact-opt-in">Organization AI opt-in.</span>
        </li>
        <li class="flex min-w-0 flex-wrap items-center gap-(--eg-space-2)">
          <span hlmBadge [variant]="'outline'" i18n="@@authoring.generation.fact-permission-badge"
            >Allowed</span
          >
          <span i18n="@@authoring.generation.fact-permission"
            >Permission to generate is granted.</span
          >
        </li>
        <li class="flex min-w-0 flex-wrap items-center gap-(--eg-space-2)">
          <span hlmBadge [variant]="'outline'">{{ estimate.model_tier }}</span>
          <span i18n="@@authoring.generation.fact-tier">Model tier of this request.</span>
        </li>
        <li class="flex min-w-0 flex-wrap items-center gap-(--eg-space-2)">
          <span hlmBadge [variant]="'outline'"
            ><bdi>{{ estimate.output_schema_version }}</bdi></span
          >
          <span i18n="@@authoring.generation.fact-schema">Output schema version.</span>
        </li>
        <li class="flex min-w-0 flex-wrap items-center gap-(--eg-space-2)" data-estimate-profile>
          <span i18n="@@authoring.generation.fact-profile-choice"
            >Role prompt of this request:</span
          >
          <bdi class="wrap-anywhere">{{ profile() }}</bdi>
        </li>
        @if (flow.input().runNote !== '') {
          <li data-estimate-run-note i18n="@@authoring.generation.fact-run-note">
            A one-run note is included.
          </li>
        }
      </ul>
    }
    <p class="m-0 text-sm text-muted-foreground" i18n="@@authoring.generation.fact-manual">
      If any of these values is unavailable the AI call is blocked. Credits never block manual
      authoring.
    </p>
  `,
})
export class GenerationFactsComponent {
  protected readonly flow = inject(GenerationFlowStore);

  protected readonly profile = computed(() => {
    const choice = this.flow.profile();
    return choice === null ? DEFAULT_PROFILE_LABEL : profileLabel(choice);
  });
  private readonly unavailable = computed(() => UNAVAILABLE_TEXT[this.flow.locale()]);
  protected readonly cost = computed(() => {
    const micro = this.flow.costMicro();
    return micro === null ? this.unavailable() : creditDecimal(micro);
  });
  protected readonly balance = computed(() => {
    const micro = this.flow.estimateForInput()?.credits_available_micro;
    return micro === null || micro === undefined ? this.unavailable() : creditDecimal(micro);
  });
  protected readonly optIn = computed(() => {
    switch (this.flow.estimateForInput()?.opt_in) {
      case 'on':
        return $localize`:@@authoring.generation.opt-in-on:On`;
      case 'off':
        return $localize`:@@authoring.generation.opt-in-off:Off`;
      case 'pending':
        return $localize`:@@authoring.generation.opt-in-pending:Pending`;
      default:
        return this.unavailable();
    }
  });
}
