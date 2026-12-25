// The four figures above the steps: what the organization has and what the next action costs. A
// figure the server has not supplied says so; it is never shown as zero.
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  resource,
} from '@angular/core';
import { HlmCard } from '@evidgate/ui/card';

import { AiCreditDataService } from '../../../core/data/ai-credit-data.service';
import { SessionStore } from '../../../core/session/session.store';
import { creditDecimal } from '../../../shared/ui/authoring/credit-amount';
import {
  DashboardKpiComponent,
  type DashboardMetric,
} from '../../../shared/ui/dashboard/dashboard-kpi.component';
import { GenerationFlowStore } from './generation-flow.store';
import { UNAVAILABLE_TEXT } from './generation-messages';
import { GenerationRunStore } from './generation-run.store';

type OutputKind = 'checklist' | 'test_case';

@Component({
  selector: 'app-generation-summary',
  imports: [HlmCard, DashboardKpiComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <section hlmCard class="gap-0 overflow-hidden p-0" data-generation-summary>
      <!-- The card already draws the edge; the strip's own top and bottom rules are clipped. -->
      <app-dashboard-kpi class="-my-(--eg-border-width)" [label]="label" [metrics]="metrics()" />
    </section>
  `,
})
export class GenerationSummaryComponent {
  private readonly session = inject(SessionStore);
  private readonly data = inject(AiCreditDataService);
  private readonly flow = inject(GenerationFlowStore);
  private readonly run = inject(GenerationRunStore);

  readonly orgId = input.required<string>();
  readonly settingsVersion = input.required<number | null>();

  protected readonly label = $localize`:@@authoring.generation.summary-label:Generation summary`;
  private readonly mayReadUsage = computed(() => this.session.has('usage:read'));
  /** A run that changes state may have spent credits. A computed of its own ignores the polls. */
  private readonly runState = computed(() => this.run.detail()?.state ?? null);
  private readonly credit = resource({
    params: () => {
      const orgId = this.orgId();
      const runState = this.runState();
      return this.mayReadUsage() && orgId !== '' ? { orgId, runState } : undefined;
    },
    loader: ({ params, abortSignal }) => this.data.read(params.orgId, abortSignal),
  });

  private readonly unavailable = computed(() => UNAVAILABLE_TEXT[this.flow.locale()]);
  private readonly afterCheck = $localize`:@@authoring.generation.summary-after-check:Shown after the credit check`;

  protected readonly metrics = computed<readonly DashboardMetric[]>(() => [
    this.balance(),
    this.estimate(
      'checklist',
      $localize`:@@authoring.generation.summary-checklist:Checklist estimate`,
    ),
    this.estimate('test_case', $localize`:@@authoring.generation.summary-cases:Test-case estimate`),
    {
      id: 'settings',
      label: $localize`:@@authoring.generation.scope-settings:Settings version`,
      value: this.settingsVersion()?.toString() ?? null,
      unavailableLabel: this.unavailable(),
      detail: $localize`:@@authoring.generation.summary-settings-detail:Project AI settings`,
    },
  ]);

  /** The usage read when permitted; otherwise the figure of the last credit check. */
  private balance(): DashboardMetric {
    const metric = {
      id: 'balance',
      label: $localize`:@@authoring.generation.scope-balance:AI credit balance`,
      unavailableLabel: this.unavailable(),
    };
    if (!this.mayReadUsage()) {
      const micro = this.flow.estimateForInput()?.credits_available_micro;
      return micro === null || micro === undefined
        ? { ...metric, value: null, detail: this.afterCheck }
        : {
            ...metric,
            value: creditDecimal(micro),
            detail: $localize`:@@authoring.generation.summary-from-check:From the last credit check`,
          };
    }
    if (!this.credit.hasValue()) {
      const loading = $localize`:@@authoring.generation.summary-loading:Loading`;
      return {
        ...metric,
        value: null,
        detail: '',
        unavailableLabel: this.credit.isLoading() ? loading : metric.unavailableLabel,
      };
    }
    const view = this.credit.value();
    const month = view.period_start?.slice(0, 7);
    const cap = view.period_cap_micro === null ? null : creditDecimal(view.period_cap_micro);
    return {
      ...metric,
      value: view.balance_micro === null ? null : creditDecimal(view.balance_micro),
      detail:
        cap === null || month === undefined
          ? ''
          : $localize`:@@authoring.generation.summary-ceiling:Monthly ceiling ${cap}:cap:\u00a0· ${month}:month:`,
    };
  }

  private estimate(kind: OutputKind, label: string): DashboardMetric {
    const micro = this.flow.outputKind() === kind ? this.flow.costMicro() : null;
    return {
      id: kind,
      label,
      value: micro === null ? null : creditDecimal(micro),
      unavailableLabel: $localize`:@@authoring.generation.summary-not-estimated:Not estimated`,
      detail:
        micro === null
          ? this.afterCheck
          : $localize`:@@authoring.generation.summary-for-input:AI credits for the current input`,
    };
  }
}
