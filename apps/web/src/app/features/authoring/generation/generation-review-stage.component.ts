import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  Injector,
  linkedSignal,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';

import { SessionStore } from '../../../core/session/session.store';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { EmptyPatternComponent } from '../../../shared/ui/states/empty-pattern.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { ChecklistReviewTabComponent } from '../pending-changes/checklist-review-tab.component';
import { GenerationAcceptBarComponent } from './generation-accept-bar.component';
import { GenerationDraftListComponent } from './generation-draft-list.component';
import { GenerationProvenanceComponent } from './generation-provenance.component';
import { GenerationReviewStore } from './generation-review.store';
import { GenerationRunWaitComponent, runPhase } from './generation-run-wait.component';
import { GenerationRunStore } from './generation-run.store';

/**
 * The human review boundary of a generated checklist. Nothing is saved or approved here: queued
 * changes go to the pending-changes page, and only the chosen ready drafts are accepted.
 */
@Component({
  selector: 'app-generation-review-stage',
  imports: [
    ChecklistReviewTabComponent,
    EmptyPatternComponent,
    GenerationAcceptBarComponent,
    GenerationDraftListComponent,
    GenerationProvenanceComponent,
    GenerationRunWaitComponent,
    HlmButton,
    InlineFeedbackComponent,
    RequestStateComponent,
    RouterLink,
    SectionHeaderComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-5)' },
  templateUrl: './generation-review-stage.component.html',
})
export class GenerationReviewStageComponent {
  private readonly session = inject(SessionStore);
  private readonly policy = inject(NarrowMutationPolicy);
  protected readonly review = inject(GenerationReviewStore);
  private readonly run = inject(GenerationRunStore);
  private readonly injector = inject(Injector);
  private readonly queuePanel = viewChild<ElementRef<HTMLElement>>('queuePanel');
  protected readonly phase = computed(() => runPhase(this.run, this.review.detail()));

  /** Readers and narrow screens read the drafts; accepting and queueing are not offered. */
  protected readonly canAct = computed(
    () => this.session.has('authoring:write') && !this.policy.narrow(),
  );
  protected readonly drafts = computed(() =>
    this.review.drafts().filter((draft) => draft.entityKind === 'checklist_item'),
  );
  protected readonly loading = computed(() => this.drafts().length === 0 && this.review.loading());
  protected readonly openItemId = linkedSignal({
    source: this.review.runId,
    computation: (): string | null => null,
  });
  protected readonly queueLink = computed(() => [
    '/orgs',
    this.session.currentProject()?.org_id ?? '',
    'projects',
    this.review.projectId() ?? '',
    'pending-changes',
  ]);

  /** The panel opens below the list, so focus carries the user to it. */
  protected openQueue(itemId: string | null): void {
    this.openItemId.set(itemId);
    afterNextRender(() => this.queuePanel()?.nativeElement.focus(), { injector: this.injector });
  }
}
