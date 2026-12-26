// What a result stage shows before there is a finished run to read: no run, a run still loading or
// executing, or a failed read. An absent result is never worded as an empty one.
import { ChangeDetectionStrategy, Component, inject, input } from '@angular/core';
import type { GenerationDetailDto } from '@evidgate/sdk';

import { EmptyPatternComponent } from '../../../shared/ui/states/empty-pattern.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { isLiveState } from './generation-models';
import { GenerationRunStore } from './generation-run.store';

export type RunPhase = 'none' | 'loading' | 'error' | 'live' | 'ready';

export function runPhase(
  run: InstanceType<typeof GenerationRunStore>,
  detail: GenerationDetailDto | null,
): RunPhase {
  if (detail !== null) return isLiveState(detail.state) ? 'live' : 'ready';
  if (run.error() !== null) return 'error';
  return run.runId() === null ? 'none' : 'loading';
}

@Component({
  selector: 'app-generation-run-wait',
  imports: [EmptyPatternComponent, InlineFeedbackComponent, RequestStateComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `
    @switch (phase()) {
      @case ('loading') {
        <app-request-state [status]="'loading'" />
      }
      @case ('error') {
        <app-request-state
          [status]="'error'"
          [error]="run.error()"
          [retryEligible]="!run.waiting()"
          (retry)="run.refresh()"
        />
      }
      @case ('live') {
        <app-inline-feedback
          data-run-live
          [tone]="'info'"
          [announcement]="'off'"
          i18n-title="@@authoring.generation.run-live-title"
          title="Generation is still running"
          i18n-description="@@authoring.generation.run-live-description"
          description="Drafts appear here when the run finishes. Follow it in the Progress step."
        />
      }
      @default {
        <app-empty-pattern
          [page]="true"
          i18n-title="@@authoring.generation.no-run-title"
          title="Nothing to review yet"
          i18n-description="@@authoring.generation.no-run-description"
          description="Start a generation or open a finished run to review its drafts."
        />
      }
    }
  `,
})
export class GenerationRunWaitComponent {
  protected readonly run = inject(GenerationRunStore);

  readonly phase = input.required<RunPhase>();
}
