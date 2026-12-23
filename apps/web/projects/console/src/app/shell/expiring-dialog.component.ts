import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';

@Component({
  selector: 'ops-expiring-dialog',
  imports: [HlmButton, HlmDialogImports],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="open() ? 'open' : 'closed'"
      [autoFocus]="'[data-stay]'"
      [aria-modal]="true"
      (closed)="onClosed()"
    >
      <hlm-dialog-content *hlmDialogPortal [size]="'md'" [showCloseButton]="false">
        <hlm-dialog-header>
          <h2 hlmDialogTitle i18n="@@console.session.expiring.title">
            Your session is about to expire
          </h2>
        </hlm-dialog-header>
        <p hlmDialogDescription i18n="@@console.session.expiring.body">
          In 2 minutes without activity you will be signed out and unsaved input will be discarded.
          The 8-hour session limit cannot be extended.
        </p>
        @if (failed()) {
          <p
            class="m-0 text-sm text-(--eg-danger-fg)"
            role="alert"
            i18n="@@console.session.expiring.failed"
          >
            The session could not be extended. Try again.
          </p>
        }
        <hlm-dialog-footer>
          <button
            type="button"
            hlmBtn
            [variant]="'outline'"
            (click)="signOut.emit()"
            i18n="@@console.shell.sign-out"
          >
            Sign out
          </button>
          <button
            type="button"
            hlmBtn
            data-stay
            (click)="stay.emit()"
            i18n="@@console.session.expiring.stay"
          >
            Stay signed in
          </button>
        </hlm-dialog-footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class ExpiringDialogComponent {
  readonly open = input.required<boolean>();
  readonly failed = input(false);
  readonly stay = output<void>();
  readonly signOut = output<void>();
  readonly dismissed = output<void>();

  protected onClosed(): void {
    if (this.open()) this.dismissed.emit();
  }
}
