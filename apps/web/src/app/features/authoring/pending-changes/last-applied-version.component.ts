import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  resource,
} from '@angular/core';
import type { AuthoringVersionListItemDto } from '@evidgate/sdk';
import { HlmCard } from '@evidgate/ui/card';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { PENDING_UI } from './pending-changes.ui-copy';
import { AuthoringVersionsDataService } from '../../../core/data/authoring-versions-data.service';

interface Batch {
  readonly id: string;
  readonly createdAt: string;
  readonly reason: string | null;
}

/** The newest two batches of the project's version timeline, which arrives newest first. */
function newestBatches(rows: readonly AuthoringVersionListItemDto[]): readonly Batch[] {
  const batches = new Map<string, Batch>();
  for (const row of rows) {
    const seen = batches.get(row.batch_id);
    if (!seen && batches.size === 2) break;
    batches.set(row.batch_id, {
      id: row.batch_id,
      createdAt: seen?.createdAt ?? row.created_at,
      reason: seen?.reason ?? row.reason,
    });
  }
  return [...batches.values()];
}

/**
 * One batch writes one version per entity, so a large batch can fill the page on its own; the
 * previous one is then reported as not listed rather than dropped.
 */
const RECENT_LIMIT = 50;

@Component({
  selector: 'app-last-applied-version',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HlmCard, AbsoluteTimeComponent],
  template: `
    @if (failed()) {
      <p class="m-0 text-sm text-muted-foreground" data-pending-last-version-failed>
        {{ ui.latestVersionFailed }}
      </p>
    } @else if (batches()[0]; as latest) {
      <section
        hlmCard
        class="grid min-w-0 gap-(--eg-space-2) p-(--eg-space-5)"
        data-pending-last-version
        [attr.aria-label]="ui.latestVersion"
      >
        <h2 class="m-0 text-base font-semibold">{{ ui.latestVersion }}</h2>
        <p class="m-0 wrap-anywhere">
          <app-absolute-time [value]="latest.createdAt" />
          @if (latest.reason) {
            · <bdi>{{ latest.reason }}</bdi>
          }
        </p>
        @if (batches()[1]; as previous) {
          <p class="m-0 text-sm text-muted-foreground" data-pending-previous-version>
            {{ ui.previousVersion }} · <app-absolute-time [value]="previous.createdAt" />
          </p>
        } @else if (truncated()) {
          <p class="m-0 text-sm text-muted-foreground" data-pending-previous-unlisted>
            {{ ui.previousVersionUnlisted }}
          </p>
        }
      </section>
    }
  `,
  styles: `
    :host {
      display: block;
      min-inline-size: 0;
    }
  `,
})
export class LastAppliedVersionComponent {
  private readonly data = inject(AuthoringVersionsDataService);
  readonly projectId = input.required<string>();
  /** The batch this screen just applied; a new one reads the timeline again. */
  readonly committed = input<string | null>(null);
  protected readonly ui = PENDING_UI;
  private readonly versions = resource({
    params: () =>
      this.projectId() ? { project: this.projectId(), committed: this.committed() } : undefined,
    loader: ({ params, abortSignal }) =>
      this.data.recent(params.project, RECENT_LIMIT, abortSignal),
  });
  protected readonly failed = computed(() => this.versions.status() === 'error');
  protected readonly truncated = computed(
    () => this.versions.hasValue() && this.versions.value().next_cursor !== null,
  );
  protected readonly batches = computed(() =>
    this.versions.hasValue() ? newestBatches(this.versions.value().items) : [],
  );
}
