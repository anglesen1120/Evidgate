import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { RequirementCoverageTargetDto } from '@evidgate/sdk';
import { HlmDialogImports } from '@evidgate/ui/dialog';

import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import {
  StatusPillComponent,
  type StatusTone,
} from '../../../shared/ui/chips/status-pill.component';
import { RequirementLinkCompareComponent } from './requirement-link-compare.component';
import { linkState } from './requirement-link-state';
import { REQUIREMENT_TARGET_DIALOG_COPY } from './requirement-target-dialog.copy';

/**
 * Read-only detail of one link: which item or case it pins, the version it was pinned to and,
 * for a stale pin, that version's text beside the current one.
 */
@Component({
  selector: 'app-requirement-target-dialog',
  imports: [
    HlmDialogImports,
    CopyableIdentifierComponent,
    StatusPillComponent,
    RequirementLinkCompareComponent,
  ],
  templateUrl: './requirement-target-dialog.component.html',
  styleUrl: './requirement-target-dialog.component.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementTargetDialogComponent {
  readonly target = input.required<RequirementCoverageTargetDto>();
  readonly currentNo = input<number | null>(null);
  readonly canChange = input(false);

  protected readonly copy = REQUIREMENT_TARGET_DIALOG_COPY;
  protected readonly isItem = computed(() => this.target().checklist_item_id !== null);
  protected readonly exactId = computed(
    () => this.target().checklist_item_id ?? this.target().manual_test_case_id ?? '',
  );
  protected readonly status = computed<{ tone: StatusTone; label: string }>(() => {
    switch (linkState(this.target())) {
      case 'current':
        return { tone: 'success', label: this.copy.statusCurrent };
      case 'changed':
        return { tone: 'warning', label: this.copy.statusStale };
      case 'unknown':
        return { tone: 'neutral', label: this.copy.statusUnknown };
    }
  });
}
