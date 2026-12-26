import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  output,
  signal,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { LiveStatusComponent } from '../../../shared/ui/states/live-status.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { ManualRunReleasePickerComponent } from './manual-run-release-picker.component';
import { RUN_BIND_COPY, RUN_PAGE_COPY } from './manual-run.copy';
import type { BindOutcome } from './manual-run.model';
import { ManualRunStore } from './manual-run.store';
import { ManualRunsRoute } from './manual-runs-route';

const COPY = {
  release: $localize`:@@authoring.manual-runs.release-picker.dialog-label:Release`,
  gone: $localize`:@@authoring.manual-runs.release-picker.gone:This release no longer exists. Nothing changed.`,
};

/**
 * Binds a release, chosen by name, to the open run. The choice stays after a refusal; `closed` says
 * the dialog is gone, so the page can return focus.
 */
@Component({
  selector: 'app-manual-run-bind-dialog',
  imports: [
    HlmButton,
    HlmDialogImports,
    InlineFeedbackComponent,
    LiveStatusComponent,
    ManualRunReleasePickerComponent,
  ],
  template: `
    <hlm-dialog
      [state]="opened() ? 'open' : 'closed'"
      [closeOnOutsidePointerEvents]="false"
      [disableClose]="true"
      [restoreFocus]="false"
      [autoFocus]="'#manual-run-bind-release'"
      [aria-label]="title"
      (closed)="closed.emit()"
    >
      <hlm-dialog-content
        *hlmDialogPortal
        [showCloseButton]="false"
        data-bind-dialog
        class="wrap-anywhere"
        (keydown.escape)="escape($event)"
      >
        <header hlmDialogHeader>
          <h2 hlmDialogTitle>{{ title }}</h2>
        </header>
        @if (route.scope(); as scope) {
          <app-manual-run-release-picker
            [inputId]="'manual-run-bind-release'"
            [label]="releaseLabel"
            [projectId]="scope.projectId"
            [value]="releaseId()"
            [readOnly]="busy()"
            [error]="fieldError()"
            (picked)="pick($event)"
          />
        }
        @if (failure(); as problem) {
          <app-inline-feedback
            data-bind-failure
            [tone]="'destructive'"
            [title]="problem.title"
            [description]="problem.detail"
          />
        }
        <app-live-status [text]="spoken()" />
        <footer hlmDialogFooter class="mt-(--eg-space-3)">
          <button
            hlmBtn
            type="button"
            data-bind-cancel
            class="min-h-(--eg-control-touch) aria-disabled:opacity-50"
            [variant]="'outline'"
            [attr.aria-disabled]="busy()"
            (click)="close()"
          >
            {{ copy.cancel }}
          </button>
          <button
            hlmBtn
            type="button"
            data-bind-confirm
            class="min-h-(--eg-control-touch) aria-disabled:opacity-50"
            [attr.aria-busy]="busy()"
            [attr.aria-disabled]="blocked()"
            (click)="bind()"
          >
            {{ busy() ? copy.binding : copy.bind }}
          </button>
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManualRunBindDialogComponent {
  protected readonly route = inject(ManualRunsRoute);
  private readonly run = inject(ManualRunStore);
  readonly closed = output<void>();

  protected readonly copy = RUN_BIND_COPY;
  protected readonly title = RUN_PAGE_COPY.changeRelease;
  protected readonly releaseLabel = COPY.release;
  protected readonly opened = signal(true);
  protected readonly busy = signal(false);
  protected readonly releaseId = signal('');
  private readonly outcome = signal<BindOutcome | null>(null);

  protected readonly fieldError = computed(() => {
    const outcome = this.outcome();
    if (outcome?.kind !== 'refused') return null;
    if (outcome.error.code === 'release_not_active') return this.copy.notActive;
    return outcome.error.status === 404 ? COPY.gone : null;
  });
  protected readonly failure = computed(() => {
    const outcome = this.outcome();
    if (outcome?.kind === 'unknown') return { title: this.copy.unknown, detail: undefined };
    if (outcome?.kind !== 'refused' || this.fieldError() !== null) return null;
    return { title: this.copy.refused, detail: outcome.error.message };
  });
  protected readonly blocked = computed(() => this.busy() || this.releaseId() === '');
  protected readonly spoken = computed(() => this.fieldError() ?? '');

  protected pick(releaseId: string): void {
    this.outcome.set(null);
    this.releaseId.set(releaseId);
  }

  protected async bind(): Promise<void> {
    if (!this.opened() || this.blocked()) return;
    this.busy.set(true);
    this.outcome.set(null);
    const outcome = await this.run.bind(this.releaseId());
    this.busy.set(false);
    if (outcome.kind === 'bound' || outcome.kind === 'closed') this.close();
    else this.outcome.set(outcome);
  }

  protected escape(event: Event): void {
    // An open release list takes this Escape itself; the dialog waits for the next one.
    if ((event.target as Element).getAttribute('aria-expanded') === 'true') return;
    event.preventDefault();
    event.stopPropagation();
    this.close();
  }

  /** A bind in flight is not abandoned: its answer decides what the header shows. */
  protected close(): void {
    if (!this.busy()) this.opened.set(false);
  }
}
