import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard } from '@evidgate/ui/card';
import { HlmCheckbox } from '@evidgate/ui/checkbox';

import {
  StatusPillComponent,
  type StatusTone,
} from '../../../shared/ui/chips/status-pill.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import type { DraftReadiness, ReviewDraft } from './generation-review.store';

type Priority = NonNullable<ReviewDraft['priority']>;

const STATE_TONES: Readonly<Record<DraftReadiness, StatusTone>> = {
  pending: 'neutral',
  ready: 'warning',
  read_failed: 'danger',
  version_moved: 'danger',
  accepted: 'success',
  not_draft: 'neutral',
};

/** Presentation only: selection, queueing and reloading are reported to the owner. */
@Component({
  selector: 'app-generation-draft-list',
  imports: [
    HlmButton,
    HlmCard,
    HlmCheckbox,
    InlineFeedbackComponent,
    RouterLink,
    StatusPillComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 gap-(--eg-space-3)' },
  templateUrl: './generation-draft-list.component.html',
})
export class GenerationDraftListComponent {
  readonly drafts = input.required<readonly ReviewDraft[]>();
  readonly selectedKeys = input<readonly string[]>([]);
  readonly selectable = input(false);
  readonly busy = input(false);
  readonly queueable = input(false);
  /** The checklist item whose queued changes are open, if any. */
  readonly openItemId = input<string | null>(null);
  /** Router commands of the case list; a draft appends its own case id. */
  readonly caseRoute = input<readonly string[] | null>(null);
  readonly toggled = output<string>();
  readonly queueRequested = output<string>();
  readonly reloadRequested = output<void>();

  protected readonly selected = computed(() => new Set(this.selectedKeys()));
  /** Test cases read as dense rows; checklist suggestions stay cards. */
  protected readonly dense = computed(() =>
    this.drafts().every((draft) => draft.entityKind === 'manual_test_case'),
  );
  protected readonly anyUnreadable = computed(() =>
    this.drafts().some((draft) => draft.readiness === 'read_failed'),
  );

  protected readonly untitled = $localize`:@@authoring.generation.unreadable-title:Draft content unavailable`;
  protected readonly aiLabel = $localize`:@@authoring.generation.ai-mark:AI generated`;
  protected readonly flaggedLabel = $localize`:@@authoring.generation.priority-flagged:Priority needs checking`;
  protected readonly priorityName = $localize`:@@authoring.generation.priority:Priority`;

  protected readonly stateTones = STATE_TONES;
  protected readonly priorityLabels: Readonly<Record<Priority, string>> = {
    critical: $localize`:@@authoring.generation.priority-critical:Critical`,
    high: $localize`:@@authoring.generation.priority-high:High`,
    medium: $localize`:@@authoring.generation.priority-medium:Medium`,
    low: $localize`:@@authoring.generation.priority-low:Low`,
  };
  protected readonly stateLabels: Readonly<Record<DraftReadiness, string>> = {
    pending: $localize`:@@authoring.generation.state-reading:Reading draft`,
    ready: $localize`:@@authoring.generation.state-unreviewed:Unreviewed draft`,
    read_failed: $localize`:@@authoring.generation.state-read-failed:Could not be read`,
    version_moved: $localize`:@@authoring.generation.state-moved:Changed since generation`,
    accepted: $localize`:@@authoring.generation.state-accepted:Accepted`,
    not_draft: $localize`:@@authoring.generation.state-not-draft:No longer a draft`,
  };
  protected readonly reasons: Partial<Record<DraftReadiness, string>> = {
    read_failed: $localize`:@@authoring.generation.reason-read-failed:This draft could not be read, so it cannot be accepted.`,
    version_moved: $localize`:@@authoring.generation.reason-moved:This draft was changed or removed after generation, so it cannot be accepted here.`,
    not_draft: $localize`:@@authoring.generation.reason-not-draft:This item is no longer a draft, so it cannot be accepted.`,
  };

  protected canQueue(draft: ReviewDraft): boolean {
    return (
      this.queueable() &&
      draft.entityKind === 'checklist_item' &&
      draft.readiness !== 'accepted' &&
      draft.title !== null
    );
  }
}
