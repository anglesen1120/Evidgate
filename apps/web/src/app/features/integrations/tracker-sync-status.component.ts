import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { AbsoluteTimeComponent } from '../../shared/time/absolute-time.component';
import { StatusPillComponent } from '../../shared/ui/chips/status-pill.component';
import { DesktopMutationDirective } from '../../shared/ui/narrow/desktop-mutation.directive';
import { NarrowMutationPolicy } from '../../shared/ui/narrow/narrow-mutation-policy';
import { SectionHeaderComponent } from '../../shared/ui/page-header/section-header.component';
import { InlineFeedbackComponent } from '../../shared/ui/states/inline-feedback.component';
import { TrackerSyncStore } from './tracker-sync.store';

/** The sync status of one connection; every reader sees it, only a writer gets `Sync now`. */
@Component({
  selector: 'app-tracker-sync-status',
  imports: [
    AbsoluteTimeComponent,
    DesktopMutationDirective,
    HlmButton,
    InlineFeedbackComponent,
    SectionHeaderComponent,
    StatusPillComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'grid min-w-0 grid-cols-[minmax(0,1fr)] gap-(--eg-space-3)' },
  template: `
    @let copy = store.copy().sync;
    <div #heading tabindex="-1">
      <app-section-header [title]="copy.title" [headingLevel]="3" [size]="'subsection'" />
    </div>
    @if (store.line(); as line) {
      <div class="flex min-w-0 flex-wrap items-center gap-(--eg-space-3)" data-sync-line>
        <app-status-pill [tone]="line.tone" [label]="line.label" />
        <p class="m-0 min-w-0 wrap-anywhere">{{ line.sentence }}</p>
      </div>
    } @else if (store.loading()) {
      <p class="m-0 text-muted-foreground" data-sync-loading>{{ copy.loading }}</p>
    }
    @if (store.loadFailed()) {
      <app-inline-feedback
        data-sync-error
        [tone]="'destructive'"
        [title]="copy.loadFailed"
        [announcement]="'off'"
        [actionLabel]="copy.retry"
        [actionDisabled]="store.waiting()"
        (action)="retry()"
      />
    }
    @if (store.status(); as status) {
      @if (status.last_completed_at || status.next_sync_at) {
        <dl class="m-0 flex min-w-0 flex-wrap gap-x-(--eg-space-7) gap-y-(--eg-space-2) text-sm">
          @if (status.last_completed_at; as completed) {
            <div class="grid min-w-0 gap-(--eg-space-1)" data-last-sync>
              <dt class="text-muted-foreground">{{ copy.lastFullSync }}</dt>
              <dd class="m-0"><app-absolute-time [value]="completed" /></dd>
            </div>
          }
          @if (status.next_sync_at; as next) {
            <div class="grid min-w-0 gap-(--eg-space-1)" data-next-sync>
              <dt class="text-muted-foreground">
                {{ store.line()?.next === 'sync' ? copy.nextSync : copy.nextTry }}
              </dt>
              <dd class="m-0"><app-absolute-time [value]="next" /></dd>
            </div>
          }
        </dl>
      }
      @if (status.last_outcome) {
        <div class="grid min-w-0 gap-(--eg-space-1) text-sm" data-sync-counts>
          <p class="m-0 text-muted-foreground">{{ copy.counts }}</p>
          <dl class="m-0 flex min-w-0 flex-wrap gap-x-(--eg-space-5) gap-y-(--eg-space-2)">
            @for (count of counts(); track count.id) {
              <div class="flex gap-(--eg-space-2)" [attr.data-count]="count.id">
                <dt class="text-muted-foreground">{{ count.label }}</dt>
                <dd class="m-0 font-medium tabular-nums">{{ count.value }}</dd>
              </div>
            }
          </dl>
        </div>
      }
      @if (showSyncNow()) {
        <button
          *appDesktopMutation
          hlmBtn
          data-sync-now
          type="button"
          [variant]="'outline'"
          class="h-auto min-h-(--eg-control-touch) w-fit whitespace-normal"
          [attr.aria-disabled]="store.busy() || store.waiting()"
          (click)="syncNow()"
        >
          {{ store.busy() ? copy.inProgress : copy.syncNow }}
        </button>
      }
      @if (canSync() && store.notice(); as notice) {
        <app-inline-feedback
          data-sync-notice
          [tone]="notice === 'failed' ? 'destructive' : 'info'"
          [title]="notice === 'failed' ? copy.requestFailed : copy.selectionRequired"
          [announcement]="'off'"
        />
      }
    }
  `,
})
export class TrackerSyncStatusComponent {
  private readonly policy = inject(NarrowMutationPolicy);
  protected readonly store = inject(TrackerSyncStore);
  private readonly heading = viewChild.required<ElementRef<HTMLElement>>('heading');

  /** Writer on a live connection. */
  readonly canSync = input.required<boolean>();

  protected readonly showSyncNow = computed(() => {
    const status = this.store.status();
    return (
      this.canSync() &&
      status !== null &&
      (status.next_sync_at !== null || status.last_outcome !== null)
    );
  });
  protected readonly counts = computed(() => {
    const status = this.store.status();
    if (!status) return [];
    const { created, updated, unchanged, items_only, skipped, removed } = status.last_counts;
    const copy = this.store.copy().result;
    return [
      { id: 'created', label: copy.created, value: created },
      { id: 'updated', label: copy.updated, value: updated },
      { id: 'unchanged', label: copy.unchanged, value: unchanged },
      { id: 'items_only', label: copy.trackerItems, value: items_only },
      { id: 'skipped', label: copy.skipped, value: skipped },
      { id: 'removed', label: copy.removed, value: removed },
    ];
  });

  /** The error panel leaves while the status loads; the heading stays, so focus moves there. */
  protected retry(): void {
    this.heading().nativeElement.focus();
    this.store.reload();
  }

  protected syncNow(): void {
    if (this.canSync() && this.policy.allowsMutation()) void this.store.syncNow();
  }
}
