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
import { ReleaseReferenceStore } from './release-reference.store';
import { ManualRunReferenceFieldComponent } from './manual-run-reference-field.component';
import { MANUAL_RUN_REFERENCE_COPY, referenceSentence } from './manual-runs.copy';
import { RUN_BIND_COPY, RUN_PAGE_COPY } from './manual-run.copy';
import type { BindOutcome } from './manual-run.model';
import { ManualRunStore } from './manual-run.store';

/**
 * Binds a release to the open run. The id stays after a refusal; `closed` says whether the run was
 * found closed, so the page can show what stayed unsaved.
 */
@Component({
  selector: 'app-manual-run-bind-dialog',
  imports: [
    HlmButton,
    HlmDialogImports,
    InlineFeedbackComponent,
    LiveStatusComponent,
    ManualRunReferenceFieldComponent,
  ],
  providers: [ReleaseReferenceStore],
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
        <app-manual-run-reference-field
          [inputId]="'manual-run-bind-release'"
          [label]="copy.releaseId"
          [value]="store.releaseId()"
          [check]="store.check()"
          [error]="fieldError()"
          [readOnly]="busy()"
          (valueChange)="edit($event)"
          (checkRequested)="store.verify()"
        />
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
  protected readonly store = inject(ReleaseReferenceStore);
  private readonly run = inject(ManualRunStore);
  readonly closed = output<void>();

  protected readonly copy = RUN_BIND_COPY;
  protected readonly title = RUN_PAGE_COPY.changeRelease;
  protected readonly opened = signal(true);
  protected readonly busy = signal(false);
  private readonly outcome = signal<BindOutcome | null>(null);

  protected readonly fieldError = computed(() => {
    if (this.store.malformed()) return MANUAL_RUN_REFERENCE_COPY.invalid;
    const outcome = this.outcome();
    if (outcome?.kind !== 'refused') return null;
    if (outcome.error.code === 'release_not_active') return this.copy.notActive;
    return outcome.error.status === 404 ? this.copy.notFound : null;
  });
  protected readonly failure = computed(() => {
    const outcome = this.outcome();
    if (outcome?.kind === 'unknown') return { title: this.copy.unknown, detail: undefined };
    if (outcome?.kind !== 'refused' || this.fieldError() !== null) return null;
    return { title: this.copy.refused, detail: outcome.error.message };
  });
  protected readonly blocked = computed(() => {
    const kind = this.store.check().kind;
    return (
      this.busy() ||
      this.store.releaseId().trim() === '' ||
      this.store.malformed() ||
      kind === 'checking' ||
      kind === 'draft'
    );
  });
  protected readonly spoken = computed(
    () => this.fieldError() ?? referenceSentence(this.store.check()),
  );

  protected edit(releaseId: string): void {
    this.outcome.set(null);
    this.store.setReleaseId(releaseId);
  }

  protected async bind(): Promise<void> {
    if (!this.opened() || this.blocked()) return;
    this.busy.set(true);
    this.outcome.set(null);
    const outcome = await this.run.bind(this.store.releaseId());
    this.busy.set(false);
    if (outcome.kind === 'bound' || outcome.kind === 'closed') this.close();
    else this.outcome.set(outcome);
  }

  protected escape(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    this.close();
  }

  /** A bind in flight is not abandoned: its answer decides what the header shows. */
  protected close(): void {
    if (!this.busy()) this.opened.set(false);
  }
}
