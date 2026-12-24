import { formatNumber } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  LOCALE_ID,
  computed,
  inject,
  input,
} from '@angular/core';
import { HlmAlertImports } from '@evidgate/ui/alert';
import { HlmButton } from '@evidgate/ui/button';
import { retryReadyFor } from '../settings-retry-ready';
import { AuditFailureComponent } from './audit-failure.component';
import { AuditStore } from './audit.store';
import { AUDIT_ACTOR_TYPE_LABELS } from './actor-type-labels';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';

// Let navigation consume the object URL before releasing it on the next task.
function revokeDeferred(url: string): void {
  setTimeout(() => URL.revokeObjectURL(url), 0);
}

@Component({
  selector: 'app-audit-export',
  imports: [HlmAlertImports, HlmButton, AbsoluteTimeComponent, AuditFailureComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'contents',
    '[attr.data-audit-export-phase]': 'store.exportState().phase',
  },
  template: `
    <div class="contents" [attr.aria-busy]="running()">
      <div
        class="flex min-w-0 flex-wrap items-center gap-2 @xl:col-start-2 @xl:row-start-1"
        data-audit-actions
      >
        <ng-content />
        <button
          type="button"
          hlmBtn
          class="w-fit max-w-full whitespace-normal"
          data-audit-export
          [disabled]="running() || !orgId() || hasDraftChanges()"
          [attr.aria-describedby]="
            hasDraftChanges() ? 'audit-export-draft-hint' : 'audit-export-scope-title'
          "
          (click)="download()"
        >
          {{ copy.export }}
        </button>
      </div>
      <section
        aria-labelledby="audit-export-scope-title"
        class="col-span-full flex min-w-0 flex-wrap gap-x-3 gap-y-1 text-xs text-muted-foreground"
      >
        <p id="audit-export-scope-title" class="m-0 font-semibold">{{ copy.scope }}</p>
        <dl
          class="m-0 flex min-w-0 flex-wrap gap-x-3 gap-y-1 [&>div]:flex [&>div]:min-w-0 [&>div]:flex-wrap [&>div]:gap-x-1 [&_dt:not(.sr-only)]:after:content-[':']"
        >
          <div>
            <dt class="sr-only">{{ copy.organization }}</dt>
            <dd class="m-0 text-foreground">{{ orgName() }}</dd>
          </div>
          @if (projectName(); as project) {
            <div>
              <dt>{{ copy.project }}</dt>
              <dd class="m-0 text-foreground">{{ project }}</dd>
            </div>
          }
          @if (appliedActor(); as actor) {
            <div>
              <dt>{{ copy.actor }}</dt>
              <dd class="m-0 text-foreground">{{ actor }}</dd>
            </div>
          }
          @if (store.filters().action; as action) {
            <div>
              <dt>{{ copy.action }}</dt>
              <dd class="m-0 text-foreground">{{ action }}</dd>
            </div>
          }
          @if (store.filters().objectType; as objectType) {
            <div>
              <dt>{{ copy.object }}</dt>
              <dd class="m-0 text-foreground">{{ objectType }}</dd>
            </div>
          }
          @if (store.filters().from; as from) {
            <div>
              <dt>{{ copy.from }}</dt>
              <dd class="m-0 text-foreground"><app-absolute-time [value]="from" /></dd>
            </div>
          }
          @if (store.filters().to; as to) {
            <div>
              <dt>{{ copy.to }}</dt>
              <dd class="m-0 text-foreground"><app-absolute-time [value]="to" /></dd>
            </div>
          }
          @if (!store.filters().from && !store.filters().to) {
            <div>
              <dt class="sr-only">{{ copy.timeRange }}</dt>
              <dd class="m-0">{{ copy.unbounded }}</dd>
            </div>
          }
        </dl>
      </section>
      @if (hasDraftChanges()) {
        <p
          id="audit-export-draft-hint"
          role="status"
          class="col-span-full text-sm text-muted-foreground"
        >
          {{ copy.unapplied }}
        </p>
      }
      <div class="col-span-full empty:sr-only" [attr.aria-live]="'polite'" aria-atomic="true">
        @if (store.exportState(); as state) {
          @if (state.phase === 'running') {
            <p
              hlmAlert
              class="bg-muted text-muted-foreground"
              role="status"
              [textContent]="progress(state.rows)"
            ></p>
          }
          @if (state.phase === 'done') {
            @if (state.capped) {
              <p
                hlmAlert
                class="bg-muted text-muted-foreground"
                role="status"
                data-audit-export-capped
              >
                {{ cappedMessage(state.rows) }}
              </p>
            } @else {
              <p
                hlmAlert
                class="bg-muted text-muted-foreground"
                role="status"
                data-audit-export-done
                [textContent]="completed(state.rows)"
              ></p>
            }
          }
        }
      </div>
      @if (failure(); as error) {
        <app-audit-failure
          class="col-span-full"
          data-audit-export-error
          [failure]="error"
          [retryEligible]="retryReady() && !hasDraftChanges()"
          (retry)="download()"
        />
      }
    </div>
  `,
})
export class AuditExportComponent {
  protected readonly store = inject(AuditStore);

  private readonly lifetime = inject(DestroyRef);

  /** The active build/app locale: the banner's count is a number, so the locale groups it. */
  private readonly locale = inject(LOCALE_ID);

  readonly orgId = input.required<string>();
  /** What the scope caption names; the file name keeps the id. */
  readonly orgName = input('');
  /** The applied project filter's name, `''` for every project. */
  readonly projectName = input('');
  readonly hasDraftChanges = input(false);
  protected readonly running = computed(() => this.store.exportState().phase === 'running');
  protected readonly failure = computed(() => {
    const state = this.store.exportState();
    return state.phase === 'failed' ? state.error : null;
  });
  protected readonly retryReady = retryReadyFor(this.failure);
  protected readonly appliedActor = computed(() => {
    const actor = this.store.filters().actorType;
    return actor ? AUDIT_ACTOR_TYPE_LABELS[actor] : '';
  });
  protected readonly copy = {
    export: $localize`:@@settings.audit.export:Export CSV`,
    scope: $localize`:@@settings.audit.export-scope-caption:Export scope:`,
    organization: $localize`:@@settings.audit.export-organization:Organization`,
    project: $localize`:@@settings.audit.project:Project`,
    actor: $localize`:@@settings.audit.actor-type:Actor type`,
    action: $localize`:@@settings.audit.filter-action:Action`,
    object: $localize`:@@settings.audit.object-type:Object type`,
    from: $localize`:@@settings.audit.export-from:From (inclusive, UTC)`,
    to: $localize`:@@settings.audit.export-to:To (exclusive, UTC)`,
    timeRange: $localize`:@@settings.audit.export-time-range:Time range`,
    unbounded: $localize`:@@settings.audit.export-unbounded:No time limit`,
    unapplied: $localize`:@@settings.audit.export-unapplied:Filters have unapplied changes. Apply or clear them before exporting.`,
  };
  // The safety page bound can stop below the row cap; report the actual exported count.
  protected cappedMessage(rows: number): string {
    return $localize`:@@settings.audit.export-capped:First ${formatNumber(rows, this.locale)}:rows: rows exported — narrow the filter for a complete export.`;
  }
  protected progress(rows: number): string {
    return $localize`:@@settings.audit.export-progress:Exporting… ${formatNumber(rows, this.locale)}:rows: rows`;
  }
  protected completed(rows: number): string {
    return $localize`:@@settings.audit.export-done:Exported ${formatNumber(rows, this.locale)}:rows: rows.`;
  }

  protected async download(): Promise<void> {
    if (this.running() || !this.orgId() || this.hasDraftChanges()) return;
    const orgId = this.orgId();
    const csv = await this.store.exportCsv(orgId);
    if (csv === null || this.lifetime.destroyed || orgId !== this.orgId()) return;
    const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
    const anchor = document.createElement('a');
    try {
      anchor.href = url;
      anchor.download = `evidgate-audit-${orgId}-${new Date().toISOString().slice(0, 10)}.csv`;
      document.body.append(anchor);
      anchor.click();
    } finally {
      anchor.remove();
      revokeDeferred(url);
    }
  }
}
