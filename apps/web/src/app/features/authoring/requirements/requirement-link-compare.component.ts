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

import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import { REQUIREMENT_TARGET_DIALOG_COPY } from './requirement-target-dialog.copy';
import { RequirementsRoute } from './requirements-route';
import { REQUIREMENTS_PAGE_SIZE } from './requirements.model';

/** The text a stale link pins beside the text of the current version. */
@Component({
  selector: 'app-requirement-link-compare',
  imports: [HlmButton],
  templateUrl: './requirement-link-compare.component.html',
  styleUrl: './requirement-link-compare.component.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementLinkCompareComponent {
  private readonly data = inject(RequirementsDataService);
  private readonly route = inject(RequirementsRoute);

  readonly target = input.required<RequirementCoverageTargetDto>();
  /** A moved head reads the current text again. */
  readonly headNo = input<number | null>(null);

  protected readonly copy = REQUIREMENT_TARGET_DIALOG_COPY;

  private readonly scope = computed(() => {
    const scope = this.route.scope();
    const requirementId = this.route.requirementId();
    return scope && requirementId ? { projectId: scope.projectId, requirementId } : undefined;
  });
  // History is newest first and paged; older pages are read only when asked for.
  private readonly cursor = linkedSignal<RequirementCoverageTargetDto, string | null>({
    source: this.target,
    computation: () => null,
  });
  private readonly heading = viewChild<ElementRef<HTMLElement>>('compareHeading');
  private readonly earlierHeading = viewChild<ElementRef<HTMLElement>>('earlierHeading');

  protected readonly pinned = resource({
    params: () => {
      const scope = this.scope();
      return scope
        ? { ...scope, versionId: this.target().version_id, cursor: this.cursor() }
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
    params: () => {
      const scope = this.scope();
      return scope ? { ...scope, headNo: this.headNo() } : undefined;
    },
    loader: ({ params, abortSignal }) =>
      this.data.getRequirement(params.projectId, params.requirementId, abortSignal),
  });

  // Read, or known to be unreadable: a pin older than the oldest page is neither yet.
  private readonly pinnedSettled = computed(() => {
    if (!this.pinned.hasValue() || this.pinned.isLoading()) return false;
    const { version, nextCursor } = this.pinned.value();
    return version !== null || nextCursor === null;
  });

  /** The current version on screen beside the pinned text, or `null` while either is not readable. */
  readonly seen = computed(() =>
    this.pinnedSettled() && this.current.hasValue() && !this.current.isLoading()
      ? this.current.value().view
      : null,
  );

  reload(): void {
    this.current.reload();
  }

  focusHeading(): void {
    this.heading()?.nativeElement.focus();
  }

  protected loadOlder(next: string): void {
    // The button leaves the page while the next one loads; keep focus inside the dialog.
    this.earlierHeading()?.nativeElement.focus();
    this.cursor.set(next);
  }
}
