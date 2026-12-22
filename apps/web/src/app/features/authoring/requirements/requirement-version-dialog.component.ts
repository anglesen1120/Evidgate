import { ChangeDetectionStrategy, Component, inject, input, output } from '@angular/core';
import type { RequirementVersionDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmIcon } from '@evidgate/ui/icon';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { RequirementHistoryStore } from './requirement-history.store';
import { REQUIREMENT_HISTORY_COPY, requirementSourceLabel } from './requirement-history.copy';

@Component({
  selector: 'app-requirement-version-dialog',
  imports: [
    HlmButton,
    HlmDialogImports,
    HlmIcon,
    AbsoluteTimeComponent,
    CopyableIdentifierComponent,
  ],
  templateUrl: './requirement-version-dialog.component.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementVersionDialogComponent {
  protected readonly history = inject(RequirementHistoryStore);
  readonly version = input.required<RequirementVersionDto>();
  readonly closed = output<void>();
  readonly restore = output<RequirementVersionDto>();

  protected readonly copy = REQUIREMENT_HISTORY_COPY;
  protected readonly titleId = 'requirement-version-title';
  protected readonly descriptionId = 'requirement-version-description';

  protected sourceLabel(source: string): string {
    return requirementSourceLabel(source);
  }

  protected close(): void {
    this.closed.emit();
  }

  protected startRestore(): void {
    if (this.history.canRestore()) {
      this.restore.emit(this.version());
    }
  }
}
