import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import type { TestReportShareDto } from '@evidgate/sdk';
import { SessionStore } from '../../../core/session/session.store';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import {
  REPORT_SHARE_COPY,
  REPORT_SHARE_REFUSALS,
  REPORT_SHARE_REVOKE_COPY,
} from './report-share.copy';
import { ReportShareStore } from './report-share.store';

/** Confirms one revocation; `closed` carries whether the link is now revoked. */
@Component({
  selector: 'app-report-share-revoke-dialog',
  imports: [HlmButton, HlmDialogImports, AbsoluteTimeComponent, InlineFeedbackComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="opened() ? 'open' : 'closed'"
      [role]="'alertdialog'"
      [closeOnOutsidePointerEvents]="false"
      [disableClose]="true"
      [restoreFocus]="false"
      [autoFocus]="'[data-share-keep]'"
      [aria-label]="copy.title"
      (closed)="closed.emit(done)"
    >
      <hlm-dialog-content
        *hlmDialogPortal
        [showCloseButton]="false"
        data-share-revoke-dialog
        class="wrap-anywhere"
        (keydown.escape)="escape($event)"
      >
        <header hlmDialogHeader>
          <h2 hlmDialogTitle>{{ copy.title }}</h2>
        </header>
        <p hlmDialogDescription>{{ copy.warning }}</p>
        <dl class="m-0 grid min-w-0 grid-cols-[auto_minmax(0,1fr)] gap-x-(--eg-space-4) text-sm">
          <dt class="text-muted-foreground">{{ columns.created }}</dt>
          <dd class="m-0"><app-absolute-time [value]="row().created_at" /></dd>
          <dt class="text-muted-foreground">{{ columns.expires }}</dt>
          <dd class="m-0"><app-absolute-time [value]="row().expires_at" /></dd>
        </dl>
        @if (refusal(); as message) {
          <app-inline-feedback
            data-share-revoke-error
            [tone]="'destructive'"
            [title]="copy.failed"
            [description]="message"
          />
        }
        <footer hlmDialogFooter class="mt-(--eg-space-3)">
          <button
            hlmBtn
            type="button"
            data-share-keep
            class="min-h-(--eg-control-touch)"
            [variant]="'outline'"
            [disabled]="store.revoking()"
            (click)="close()"
          >
            {{ copy.cancel }}
          </button>
          <button
            hlmBtn
            type="button"
            data-share-confirm
            class="min-h-(--eg-control-touch)"
            [variant]="'destructive'"
            [attr.aria-busy]="store.revoking()"
            [attr.aria-disabled]="blocked()"
            (click)="confirm()"
          >
            {{ store.revoking() ? copy.confirming : copy.confirm }}
          </button>
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class ReportShareRevokeDialogComponent {
  protected readonly store = inject(ReportShareStore);
  private readonly viewport = inject(NarrowMutationPolicy);
  readonly row = input.required<TestReportShareDto>();
  readonly closed = output<boolean>();

  protected readonly copy = REPORT_SHARE_REVOKE_COPY;
  protected readonly columns = REPORT_SHARE_COPY;
  protected readonly opened = signal(true);
  protected done = false;
  protected readonly blocked = computed(
    () => this.store.revoking() || !this.store.revokeReady() || !this.viewport.canMutate(),
  );
  protected readonly refusal = computed(() => {
    const failure = this.store.revokeError();
    return failure ? (REPORT_SHARE_REFUSALS[failure.kind] ?? failure.message) : null;
  });

  constructor() {
    this.store.resetRevoke();
    const off = inject(SessionStore).onSessionEnd(() => this.close());
    inject(DestroyRef).onDestroy(() => {
      off();
      this.store.resetRevoke();
    });
  }

  protected async confirm(): Promise<void> {
    if (!this.opened() || this.blocked() || !this.viewport.allowsMutation()) return;
    if (await this.store.revoke(this.row().share_id)) {
      this.done = true;
      this.close();
    }
  }

  protected escape(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    if (!this.store.revoking()) this.close();
  }

  close(): void {
    this.opened.set(false);
  }
}
