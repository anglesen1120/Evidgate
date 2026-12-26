import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

import type { DecisionViewModel } from '../../../shared/run/decision-view-model';
import { InlineFeedbackComponent } from '../../../shared/ui/states';

/** Says that the run has evidence the shown decision does not cover. Renders nothing otherwise. */
@Component({
  selector: 'app-newer-evidence-notice',
  imports: [InlineFeedbackComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0 empty:hidden' },
  template: `
    @if (text(); as description) {
      <app-inline-feedback
        data-run-newer-evidence
        [tone]="'warning'"
        [title]="title"
        [description]="description"
      />
    }
  `,
})
export class NewerEvidenceNoticeComponent {
  readonly decision = input.required<DecisionViewModel | null>();

  protected readonly title = $localize`:@@runs.newer-evidence.title:Newer evidence is not evaluated`;
  protected readonly text = computed(() => {
    const decision = this.decision();
    if (decision?.kind !== 'evaluated' || decision.newerEvidenceRevision === undefined) return null;
    return $localize`:@@runs.newer-evidence.text:Newer evidence revision ${decision.newerEvidenceRevision}:newer: is not evaluated yet; this decision covers revision ${decision.evidenceRevision}:covered:.`;
  });
}
