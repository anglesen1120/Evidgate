import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { HlmButton } from '@evidgate/ui/button';
import { REQUIREMENT_COVERAGE_COPY } from './requirement-coverage.copy';
import { RequirementCoverageStore } from './requirement-coverage.store';

@Component({
  selector: 'app-requirement-coverage',
  imports: [RequestStateComponent, HlmButton],
  templateUrl: './requirement-coverage.component.html',
  styleUrl: './requirement-coverage.component.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementCoverageComponent {
  protected readonly coverage = inject(RequirementCoverageStore);
  readonly requirementId = input<string | null>(null);

  protected readonly copy = REQUIREMENT_COVERAGE_COPY;
  protected readonly requestStatus = computed(() => {
    const status = this.coverage.status();
    return status === 'idle' ? 'loading' : status;
  });
  // Drafts are counted from the loaded case page only; server totals never subtract them.
  protected readonly draftCount = computed(
    () => this.coverage.cases().filter((c) => c.state === 'draft').length,
  );
}
