import { ChangeDetectionStrategy, Component, computed, inject, output } from '@angular/core';
import { HlmCard } from '@evidgate/ui/card';

import { SessionStore } from '../../../core/session/session.store';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { EmptyPatternComponent } from '../../../shared/ui/states/empty-pattern.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { GenerationAcceptBarComponent } from './generation-accept-bar.component';
import { GenerationChecklistPickerComponent } from './generation-checklist-picker.component';
import { GenerationDraftListComponent } from './generation-draft-list.component';
import { GenerationProvenanceComponent } from './generation-provenance.component';
import { GenerationReviewStore } from './generation-review.store';
import { GenerationRunWaitComponent, runPhase } from './generation-run-wait.component';
import { GenerationRunStore } from './generation-run.store';

/**
 * The test-case stage: pick applied checklist items for a new estimate, then read each generated
 * case in full before accepting it. Editing happens in the manual case editor.
 */
@Component({
  selector: 'app-generation-cases-stage',
  imports: [
    HlmCard,
    EmptyPatternComponent,
    GenerationAcceptBarComponent,
    GenerationChecklistPickerComponent,
    GenerationDraftListComponent,
    GenerationProvenanceComponent,
    GenerationRunWaitComponent,
    InlineFeedbackComponent,
    RequestStateComponent,
    SectionHeaderComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
  templateUrl: './generation-cases-stage.component.html',
})
export class GenerationCasesStageComponent {
  private readonly session = inject(SessionStore);
  private readonly policy = inject(NarrowMutationPolicy);
  protected readonly review = inject(GenerationReviewStore);
  private readonly run = inject(GenerationRunStore);
  protected readonly phase = computed(() => runPhase(this.run, this.review.detail()));
  readonly estimateRequested = output<void>();

  protected readonly canGenerate = computed(
    () => this.session.has('authoring:generate') && !this.policy.narrow(),
  );
  protected readonly canAct = computed(
    () => this.session.has('authoring:write') && !this.policy.narrow(),
  );
  protected readonly caseRun = computed(() => this.review.detail()?.action === 'test_case');
  protected readonly drafts = computed(() =>
    this.review.drafts().filter((draft) => draft.entityKind === 'manual_test_case'),
  );
  protected readonly loading = computed(() => this.drafts().length === 0 && this.review.loading());
  protected readonly caseRoute = computed(() => [
    '/orgs',
    this.session.currentProject()?.org_id ?? '',
    'projects',
    this.review.projectId() ?? '',
    'authoring',
    'cases',
  ]);
}
