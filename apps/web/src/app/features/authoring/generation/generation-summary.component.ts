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
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import type { NavIconName } from '../../../shell/nav/nav.models';
import { creditDecimal } from '../../../shared/ui/authoring/credit-amount';
import { GenerationFlowStore } from './generation-flow.store';
import { UNAVAILABLE_TEXT } from './generation-messages';
import { GenerationRunStore } from './generation-run.store';

type OutputKind = 'checklist' | 'test_case';

interface SummaryFigure {
  readonly id: string;
  readonly icon: NavIconName;
  readonly label: string;
  readonly value: string | null;
  readonly detail: string;
  readonly unavailableLabel: string;
}

@Component({
  selector: 'app-generation-summary',
  imports: [HlmCard, ShellIconComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    <section hlmCard class="@container gap-0 overflow-hidden p-0" data-generation-summary>
      <!-- The 1px gap over the border colour draws the dividers; the card draws the edge. -->
      <dl
        class="m-0 grid min-w-0 grid-cols-2 gap-px bg-border @4xl:grid-cols-4"
        [attr.aria-label]="label"
      >
        @for (figure of figures(); track figure.id; let first = $first) {
          <div
            class="grid min-w-0 content-start gap-(--eg-space-3) bg-card p-(--eg-space-5)"
            data-summary-figure
          >
            <dt
              class="flex min-w-0 items-center gap-(--eg-space-3) text-sm font-semibold wrap-anywhere"
            >
              <span
                aria-hidden="true"
                class="grid size-7 shrink-0 place-items-center rounded-md"
                [class]="
                  first
                    ? 'bg-(--eg-accent-soft) text-primary'
                    : 'bg-(--eg-neutral-bg) text-(--eg-neutral-fg)'
                "
              >
                <app-shell-icon [name]="figure.icon" class="size-(--eg-space-5)" />
              </span>
              {{ figure.label }}
            </dt>
            <dd class="m-0 grid min-w-0 gap-(--eg-space-2) wrap-anywhere">
              <strong
                class="tabular-nums"
                [class]="
                  figure.value === null
                    ? 'text-sm text-muted-foreground'
                    : 'font-(family-name:--eg-font-display) text-xl font-bold'
                "
                >{{ figure.value ?? figure.unavailableLabel }}</strong
              >
              @if (figure.detail) {
                <span class="text-xs text-muted-foreground">{{ figure.detail }}</span>
              }
            </dd>
          </div>
        }
      </dl>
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

  protected readonly figures = computed<readonly SummaryFigure[]>(() => [
    this.balance(),
    this.estimate(
      'checklist',
      'queue',
      $localize`:@@authoring.generation.summary-checklist:Checklist estimate`,
    ),
    this.estimate(
      'test_case',
      'run',
      $localize`:@@authoring.generation.summary-cases:Test-case estimate`,
    ),
    {
      id: 'settings',
      icon: 'sliders',
      label: $localize`:@@authoring.generation.scope-settings:Settings version`,
      value: this.settingsVersion()?.toString() ?? null,
      unavailableLabel: this.unavailable(),
      detail: $localize`:@@authoring.generation.summary-settings-detail:Project AI settings`,
    },
  ]);

  /** The usage read when permitted; otherwise the figure of the last credit check. */
  private balance(): SummaryFigure {
    const figure = {
      id: 'balance',
      icon: 'grid' as const,
      label: $localize`:@@authoring.generation.scope-balance:AI credit balance`,
      unavailableLabel: this.unavailable(),
    };
    if (!this.mayReadUsage()) {
      const micro = this.flow.estimateForInput()?.credits_available_micro;
      return micro === null || micro === undefined
        ? { ...figure, value: null, detail: this.afterCheck }
        : {
            ...figure,
            value: creditDecimal(micro),
            detail: $localize`:@@authoring.generation.summary-from-check:From the last credit check`,
          };
    }
    if (!this.credit.hasValue()) {
      const loading = $localize`:@@authoring.generation.summary-loading:Loading`;
      return {
        ...figure,
        value: null,
        detail: '',
        unavailableLabel: this.credit.isLoading() ? loading : figure.unavailableLabel,
      };
    }
    const view = this.credit.value();
    const month = view.period_start?.slice(0, 7);
    const cap = view.period_cap_micro === null ? null : creditDecimal(view.period_cap_micro);
    return {
      ...figure,
      value: view.balance_micro === null ? null : creditDecimal(view.balance_micro),
      detail:
        cap === null || month === undefined
          ? ''
          : $localize`:@@authoring.generation.summary-ceiling:Monthly ceiling ${cap}:cap:\u00a0· ${month}:month:`,
    };
  }

  private estimate(kind: OutputKind, icon: NavIconName, label: string): SummaryFigure {
    const micro = this.flow.outputKind() === kind ? this.flow.costMicro() : null;
    return {
      id: kind,
      icon,
      label,
      value: micro === null ? null : creditDecimal(micro),
      unavailableLabel: $localize`:@@authoring.generation.summary-not-estimated:Not estimated`,
      detail:
        micro === null
          ? this.afterCheck
          : $localize`:@@authoring.generation.summary-for-input:At most, in AI credits, for the current input`,
    };
  }
}
