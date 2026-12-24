import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  type ElementRef,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import type { ManualRunCloseDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { LoadingPatternComponent } from '../../../shared/ui/states/loading-pattern.component';
import { ManualRunCloseStore } from './manual-run-close.store';
import { ManualRunCountsComponent } from './manual-run-counts.component';
import { MANUAL_RUN_COPY } from './manual-runs.copy';
import { boundTo, RUN_CLOSE_COPY, unsentCases } from './manual-run.copy';
import { isRunClosed, type RefCheck } from './manual-run.model';

/** How the dialog ended: the close receipt, a run found already closed, or nothing done. */
export type CloseDialogResult =
  | { readonly kind: 'closed'; readonly receipt: ManualRunCloseDto }
  | { readonly kind: 'already-closed' }
  | { readonly kind: 'dismissed' };

/** Names what closing freezes, from counts read now, then sends the one close intent. */
@Component({
  selector: 'app-manual-run-close-dialog',
  imports: [
    HlmButton,
    HlmDialogImports,
    InlineFeedbackComponent,
    LoadingPatternComponent,
    ManualRunCountsComponent,
  ],
  template: `
    <hlm-dialog
      [state]="opened() ? 'open' : 'closed'"
      [role]="'alertdialog'"
      [closeOnOutsidePointerEvents]="false"
      [disableClose]="true"
      [restoreFocus]="false"
      [autoFocus]="'[data-close-cancel]'"
      [aria-label]="copy.title"
      (closed)="closed.emit(result)"
    >
      <hlm-dialog-content
        *hlmDialogPortal
        [showCloseButton]="false"
        data-close-dialog
        class="wrap-anywhere"
        (keydown.escape)="escape($event)"
      >
        <header hlmDialogHeader>
          <h2 hlmDialogTitle>{{ copy.title }}</h2>
        </header>
        <p hlmDialogDescription>{{ copy.final }}</p>
        @switch (store.countsStatus()) {
          @case ('ready') {
            @if (store.counts(); as counts) {
              <app-manual-run-counts [counts]="counts" [showTotal]="true" />
              @if (noResults()) {
                <app-inline-feedback
                  data-close-no-results
                  [tone]="'warning'"
                  [title]="copy.noResults"
                  [announcement]="'off'"
                />
              }
            }
          }
          @case ('error') {
            <app-inline-feedback
              data-close-counts-failed
              [tone]="'destructive'"
              [title]="copy.countsFailed"
              [description]="store.countsError()?.message"
              [actionLabel]="retryLabel"
              (action)="store.loadCounts()"
            />
          }
          @default {
            <app-loading-pattern
              [busy]="true"
              [label]="copy.countsLoading"
              [announceProgress]="false"
            />
          }
        }
        @if (releaseLine(); as line) {
          <p class="m-0" data-close-release>{{ line }}</p>
        }
        @if (releaseId()) {
          <p class="m-0 text-sm text-muted-foreground">{{ copy.separate }}</p>
        }
        @if (unsentCount() > 0) {
          <p class="m-0 font-medium text-(--eg-warning-fg)" data-close-unsent>{{ unsentLine() }}</p>
        }
        <div #problem tabindex="-1" class="outline-ring empty:hidden">
          @if (store.state() === 'refused') {
            <app-inline-feedback
              data-close-refused
              [tone]="'destructive'"
              [title]="refusal()"
              [description]="store.failure()?.message"
            />
          }
          @if (store.state() === 'unknown') {
            <app-inline-feedback data-close-unknown [tone]="'destructive'" [title]="copy.unknown">
              <button
                #retryButton
                hlmBtn
                type="button"
                data-close-retry
                [variant]="'outline'"
                class="mt-(--eg-space-2) min-h-(--eg-control-touch)"
                (click)="confirm()"
              >
                {{ retryLabel }}
              </button>
            </app-inline-feedback>
          }
        </div>
        <footer hlmDialogFooter class="mt-(--eg-space-3) flex-wrap">
          <button
            hlmBtn
            type="button"
            data-close-cancel
            class="min-h-(--eg-control-touch) aria-disabled:opacity-50"
            [variant]="'outline'"
            [attr.aria-disabled]="sending()"
            (click)="close()"
          >
            {{ copy.cancel }}
          </button>
          <button
            hlmBtn
            type="button"
            data-close-confirm
            class="min-h-(--eg-control-touch) aria-disabled:opacity-50"
            [variant]="'destructive'"
            [attr.aria-busy]="sending()"
            [attr.aria-disabled]="!store.canConfirm()"
            (click)="confirm()"
          >
            {{ sending() ? copy.busy : copy.confirm }}
          </button>
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManualRunCloseDialogComponent {
  protected readonly store = inject(ManualRunCloseStore);
  readonly releaseId = input.required<string | null>();
  readonly release = input.required<RefCheck>();
  /** Cases holding a note or file that closing would leave out. */
  readonly unsentCount = input.required<number>();
  readonly closed = output<CloseDialogResult>();

  protected readonly copy = RUN_CLOSE_COPY;
  protected readonly retryLabel = MANUAL_RUN_COPY.retry;
  protected readonly opened = signal(true);
  protected result: CloseDialogResult = { kind: 'dismissed' };
  protected readonly sending = computed(() => this.store.state() === 'sending');
  protected readonly noResults = computed(() => {
    const counts = this.store.counts();
    return counts !== null && counts.not_executed === counts.total;
  });
  protected readonly releaseLine = computed(() => {
    if (!this.releaseId()) return this.copy.unbound;
    const name = this.release().label;
    return name ? boundTo(name) : this.copy.boundUnnamed;
  });
  protected readonly unsentLine = computed(() => unsentCases(this.unsentCount()));
  protected readonly refusal = computed(() => {
    const failure = this.store.failure();
    if (failure?.code === 'release_not_active') return this.copy.releaseDraft;
    if (failure?.status === 404 && this.releaseId()) return this.copy.releaseMissing;
    return this.copy.refused;
  });

  private readonly problem = viewChild<ElementRef<HTMLElement>>('problem');
  private readonly retryButton = viewChild<ElementRef<HTMLButtonElement>>('retryButton');

  constructor() {
    this.store.reset();
    void this.store.loadCounts();
    // Refused: the message; unconfirmed: the retry that resolves it (design focus table).
    effect(() => {
      const retry = this.retryButton();
      if (retry) retry.nativeElement.focus();
      else if (this.store.state() === 'refused') this.problem()?.nativeElement.focus();
    });
  }

  protected async confirm(): Promise<void> {
    const state = this.store.state();
    if (!this.opened() || state === 'sending') return;
    if (state !== 'unknown' && !this.store.canConfirm()) return;
    const receipt = await this.store.confirm();
    if (receipt) {
      this.result = { kind: 'closed', receipt };
      this.opened.set(false);
    } else if (isRunClosed(this.store.failure())) {
      this.result = { kind: 'already-closed' };
      this.opened.set(false);
    }
  }

  protected escape(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    this.close();
  }

  protected close(): void {
    if (!this.sending()) this.opened.set(false);
  }
}
