// Stage 3: the named stages the server reports for one run, with cancel, manual refresh and the
// outcome of a run that ended. No percentage and no countdown: the client knows neither.
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import type { GenerationDetailDto } from '@evidgate/sdk';
import { HlmAlert, HlmAlertDescription } from '@evidgate/ui/alert';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { HlmIcon, type HlmIconName } from '@evidgate/ui/icon';

import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { GenerationCancelDialogComponent } from './generation-cancel-dialog.component';
import { GenerationFlowStore } from './generation-flow.store';
import {
  blockingText,
  ETA_ANNOUNCEMENT,
  GENERATION_ANNOUNCEMENT,
  outcomeText,
  RUN_TEXT,
} from './generation-messages';
import { isLiveState } from './generation-models';
import { GenerationOutcomeComponent } from './generation-outcome.component';
import { GenerationProvenanceComponent } from './generation-provenance.component';
import { GenerationRunStore } from './generation-run.store';

type StepState = 'done' | 'current' | 'pending' | 'stopped';

const SERVER_STAGES = ['queued', 'generate', 'validate'] as const;

const STEP_STATE_LABELS: Readonly<Record<StepState, string>> = {
  done: $localize`:@@authoring.generation.step-done:Done`,
  current: $localize`:@@authoring.generation.step-current:In progress`,
  pending: $localize`:@@authoring.generation.step-pending:Not started`,
  stopped: $localize`:@@authoring.generation.step-stopped:Stopped here`,
};

const STEP_ICONS: Readonly<Record<StepState, HlmIconName>> = {
  done: 'lucideCircleCheck',
  current: 'lucideClock',
  pending: 'lucideCircle',
  stopped: 'lucideOctagonX',
};

const STAGE_NAMES: Readonly<Record<(typeof SERVER_STAGES)[number], string>> = {
  queued: $localize`:@@authoring.generation.step-queued:Queued`,
  generate: $localize`:@@authoring.generation.step-generate:Generate`,
  validate: $localize`:@@authoring.generation.step-validate:Check structure`,
};

function steps(detail: GenerationDetailDto) {
  const reached = SERVER_STAGES.indexOf(detail.progress.stage);
  const stateOf = (index: number): StepState => {
    if (detail.state === 'succeeded' || index < reached) return 'done';
    if (index > reached) return 'pending';
    return isLiveState(detail.state) ? 'current' : 'stopped';
  };
  const first = {
    id: 'input',
    name:
      detail.action === 'test_case'
        ? $localize`:@@authoring.generation.step-items:Checklist items`
        : $localize`:@@authoring.generation.step-input:Input`,
    state: 'done' as StepState,
  };
  return [
    first,
    ...SERVER_STAGES.map((id, index) => ({ id, name: STAGE_NAMES[id], state: stateOf(index) })),
  ];
}

@Component({
  selector: 'app-generation-progress-stage',
  imports: [
    HlmAlert,
    HlmAlertDescription,
    HlmButton,
    HlmCardImports,
    HlmIcon,
    RequestStateComponent,
    GenerationCancelDialogComponent,
    GenerationOutcomeComponent,
    GenerationProvenanceComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './generation-progress-stage.component.html',
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
})
export class GenerationProgressStageComponent {
  private readonly policy = inject(NarrowMutationPolicy);
  private readonly flow = inject(GenerationFlowStore);
  protected readonly run = inject(GenerationRunStore);

  readonly manualRoute = input.required<readonly string[]>();
  readonly retry = output<void>();
  readonly reviewRequested = output<void>();
  readonly casesRequested = output<void>();
  readonly inputRequested = output<void>();

  protected readonly loadingLabel = $localize`:@@authoring.generation.run-loading:Loading the generation`;
  protected readonly cancelOpen = signal(false);
  protected readonly stepLabels = STEP_STATE_LABELS;
  protected readonly stepIcons = STEP_ICONS;
  protected readonly steps = computed(() => {
    const detail = this.run.detail();
    return detail === null ? [] : steps(detail);
  });
  protected readonly stateLine = computed(() => {
    const detail = this.run.detail();
    return detail === null
      ? ''
      : (GENERATION_ANNOUNCEMENT[detail.state]?.[this.flow.locale()] ?? '');
  });
  protected readonly etaLine = computed(() => {
    const eta = this.run.detail()?.progress.eta_class;
    return this.run.live() && eta ? (ETA_ANNOUNCEMENT[eta]?.[this.flow.locale()] ?? '') : '';
  });
  protected readonly succeededLine = computed(() =>
    outcomeText(this.run.detail()?.outcome_code, this.flow.locale()),
  );
  protected readonly stillRunningLine = computed(() => RUN_TEXT.stillRunning[this.flow.locale()]);
  protected readonly refusalLine = computed(() => {
    const refusal = this.run.cancelRefusal();
    return refusal === null ? null : blockingText(refusal.kind, this.flow.locale());
  });
  protected readonly canRetry = computed(() => this.flow.canGenerate() && !this.flow.narrow());

  protected askCancel(): void {
    if (this.policy.allowsMutation() && this.run.canCancel()) this.cancelOpen.set(true);
  }

  protected async cancel(): Promise<void> {
    if (!this.policy.allowsMutation()) return;
    if ((await this.run.cancel()) !== null) await this.run.refresh();
  }
}
