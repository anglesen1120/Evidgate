// Stage 2: the credit estimate of exactly the current input, every blocking state with its own
// sentence, and the dialog that alone can request a generation.
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmAlert, HlmAlertDescription } from '@evidgate/ui/alert';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';

import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { GenerationBlockedComponent } from './generation-blocked.component';
import { GenerationFactsComponent } from './generation-facts.component';
import { GenerationFlowStore } from './generation-flow.store';
import { inputBlocking } from './generation-models';
import { GenerationPreflightDialogComponent } from './generation-preflight-dialog.component';
import { GenerationRoleProfileComponent } from './generation-role-profile.component';

/** What the step shows: exactly one of these at a time. */
type EstimateView = 'preparing' | 'blocked' | 'ready' | 'used' | 'idle';

@Component({
  selector: 'app-generation-estimate-stage',
  imports: [
    RouterLink,
    HlmAlert,
    HlmAlertDescription,
    HlmButton,
    HlmCardImports,
    RequestStateComponent,
    GenerationBlockedComponent,
    GenerationFactsComponent,
    GenerationPreflightDialogComponent,
    GenerationRoleProfileComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './generation-estimate-stage.component.html',
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
})
export class GenerationEstimateStageComponent {
  private readonly policy = inject(NarrowMutationPolicy);
  protected readonly flow = inject(GenerationFlowStore);

  readonly manualRoute = input.required<readonly string[]>();
  readonly usageRoute = input.required<readonly string[] | null>();
  readonly profilesRoute = input.required<readonly string[]>();
  readonly estimateRequested = output<void>();
  readonly confirmed = output<void>();
  readonly inputRequested = output<void>();
  readonly casesRequested = output<void>();

  protected readonly estimatingLabel = $localize`:@@authoring.generation.estimating-label:Estimating the AI credit cost`;
  protected readonly confirmOpen = signal(false);
  protected readonly selectedCount = computed(() => this.flow.selectedItemIds().length);
  protected readonly view = computed<EstimateView>(() => {
    if (this.flow.preparing()) return 'preparing';
    if (this.flow.submission() !== null) return 'used';
    if (this.flow.blocking() !== null) return 'blocked';
    if (this.flow.selectionBlocked()) return 'idle';
    return this.flow.estimateForInput() === null ? 'idle' : 'ready';
  });
  /** An incomplete input is corrected on its own step; anything else may ask for a new estimate. */
  protected readonly incomplete = computed(() => inputBlocking(this.flow.input()) !== null);
  protected readonly canAsk = computed(
    () =>
      this.flow.canGenerate() &&
      !this.flow.narrow() &&
      !this.incomplete() &&
      !this.flow.selectionBlocked(),
  );
  protected readonly testCases = computed(() => this.flow.outputKind() === 'test_case');
  protected readonly blockedSubject = computed(() => {
    const index = this.flow.blocking()?.requirementIndex;
    return index === undefined ? null : (this.flow.requirements()[index]?.title ?? null);
  });
  /** A checked estimate that cannot run keeps its action, disabled, beside the reason. */
  protected readonly unavailableAction = computed(() => {
    if (this.flow.estimateForInput() === null) return null;
    if (!this.flow.canGenerate() || this.flow.narrow()) return null;
    return this.flow.outputKind();
  });

  protected ask(): void {
    if (this.policy.allowsMutation() && this.canAsk()) this.estimateRequested.emit();
  }

  protected openConfirm(): void {
    if (this.policy.allowsMutation() && this.flow.canConfirm()) this.confirmOpen.set(true);
  }

  protected resubmit(): void {
    if (this.policy.allowsMutation() && this.flow.canCreate()) this.confirmed.emit();
  }

  protected back(): void {
    if (this.testCases()) this.casesRequested.emit();
    else this.inputRequested.emit();
  }
}
