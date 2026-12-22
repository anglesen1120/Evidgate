import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { RequirementCoverageTargetDto } from '@evidgate/sdk';
import { HlmDialogImports } from '@evidgate/ui/dialog';

import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { REQUIREMENT_TARGET_DIALOG_COPY } from './requirement-target-dialog.copy';

/** Read-only detail of one link: which item or case it pins and the version it was pinned to. */
@Component({
  selector: 'app-requirement-target-dialog',
  imports: [HlmDialogImports, CopyableIdentifierComponent, StatusPillComponent],
  templateUrl: './requirement-target-dialog.component.html',
  styleUrl: './requirement-target-dialog.component.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementTargetDialogComponent {
  readonly target = input.required<RequirementCoverageTargetDto>();
  readonly currentNo = input<number | null>(null);

  protected readonly copy = REQUIREMENT_TARGET_DIALOG_COPY;
  protected readonly isItem = computed(() => this.target().checklist_item_id !== null);
  protected readonly exactId = computed(
    () => this.target().checklist_item_id ?? this.target().manual_test_case_id ?? '',
  );
}
