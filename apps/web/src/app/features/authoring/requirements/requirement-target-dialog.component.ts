import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  inject,
  input,
  linkedSignal,
  resource,
  viewChild,
} from '@angular/core';
import type { RequirementCoverageTargetDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';

import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { REQUIREMENT_TARGET_DIALOG_COPY } from './requirement-target-dialog.copy';
import { RequirementsRoute } from './requirements-route';
import { REQUIREMENTS_PAGE_SIZE } from './requirements.model';

/**
 * Read-only detail of one link: which item or case it pins, the version it was pinned to and,
 * for a stale pin, that version's text beside the current one.
 */
@Component({
  selector: 'app-requirement-target-dialog',
  imports: [HlmButton, HlmDialogImports, CopyableIdentifierComponent, StatusPillComponent],
  templateUrl: './requirement-target-dialog.component.html',
  styleUrl: './requirement-target-dialog.component.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementTargetDialogComponent {
  private readonly data = inject(RequirementsDataService);
  private readonly route = inject(RequirementsRoute);

  readonly target = input.required<RequirementCoverageTargetDto>();
  readonly currentNo = input<number | null>(null);
  readonly canChange = input(false);

  protected readonly copy = REQUIREMENT_TARGET_DIALOG_COPY;
  protected readonly isItem = computed(() => this.target().checklist_item_id !== null);
  protected readonly exactId = computed(
    () => this.target().checklist_item_id ?? this.target().manual_test_case_id ?? '',
  );

  /** Only a stale pin has two texts to compare. */
  private readonly compared = computed(() => {
    const scope = this.route.scope();
    const requirementId = this.route.requirementId();
    return this.target().stale && scope && requirementId
      ? { projectId: scope.projectId, requirementId }
      : undefined;
  });
  // History is newest first and paged; older pages are read only when asked for.
  private readonly cursor = linkedSignal<RequirementCoverageTargetDto, string | null>({
    source: this.target,
    computation: () => null,
  });
  private readonly earlierHeading = viewChild<ElementRef<HTMLElement>>('earlierHeading');

  protected readonly pinned = resource({
    params: () => {
      const compared = this.compared();
      return compared
        ? { ...compared, versionId: this.target().version_id, cursor: this.cursor() }
        : undefined;
    },
    loader: async ({ params, abortSignal }) => {
      const page = await this.data.listRequirementVersions(
        params.projectId,
        params.requirementId,
        {
          limit: REQUIREMENTS_PAGE_SIZE,
          ...(params.cursor === null ? {} : { cursor: params.cursor }),
        },
        abortSignal,
      );
      return {
        version: page.items.find((item) => item.version_id === params.versionId) ?? null,
        nextCursor: page.next_cursor ?? null,
      };
    },
  });

  protected readonly current = resource({
    params: this.compared,
    loader: ({ params, abortSignal }) =>
      this.data.getRequirement(params.projectId, params.requirementId, abortSignal),
  });

  protected loadOlder(next: string): void {
    // The button leaves the page while the next one loads; keep focus inside the dialog.
    this.earlierHeading()?.nativeElement.focus();
    this.cursor.set(next);
  }
}
