// Said when the server wants a newer sign-in before it takes a change. Nothing was sent or saved and
// nothing typed is kept; the sign-in is a full page load that returns to the console start page.

import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';

import { signInHref } from './sign-in-link';

@Component({
  selector: 'ops-reauth-dialog',
  imports: [HlmButton, HlmDialogImports],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="open() ? 'open' : 'closed'"
      [autoFocus]="'[data-cancel]'"
      [restoreFocus]="false"
      [aria-modal]="true"
      (closed)="dismiss()"
    >
      <hlm-dialog-content *hlmDialogPortal [size]="'md'" [showCloseButton]="false">
        <hlm-dialog-header>
          <h2 hlmDialogTitle>{{ title() }}</h2>
        </hlm-dialog-header>
        <p hlmDialogDescription>{{ body() }}</p>
        <p class="m-0 text-sm" i18n="@@console.reauth.return">
          What you typed is not kept. You will return to the console start page: open this screen
          again and enter it again.
        </p>
        <hlm-dialog-footer>
          <button
            type="button"
            hlmBtn
            data-cancel
            [variant]="'outline'"
            (click)="closed.emit()"
            i18n="@@console.reauth.cancel"
          >
            Cancel
          </button>
          <a hlmBtn [href]="href" i18n="@@console.session.sign-in-again">Sign in again</a>
        </hlm-dialog-footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class ReauthDialogComponent {
  readonly open = input.required<boolean>();
  /** `secret`: the change writes a secret. `command`: any other command that needs a newer sign-in. */
  readonly kind = input<'secret' | 'command'>('secret');
  /** The dialog was dismissed; the consumer returns focus to the control whose command needed it. */
  readonly closed = output<void>();

  protected readonly href = signInHref(null);
  protected readonly title = computed(() =>
    this.kind() === 'secret'
      ? $localize`:@@console.reauth.secret-title:Sign in again to change a secret`
      : $localize`:@@console.reauth.command-title:Sign in again to continue`,
  );
  protected readonly body = computed(() =>
    this.kind() === 'secret'
      ? $localize`:@@console.reauth.secret-body:The server accepts a secret only from a sign-in made in the last 15 minutes. Nothing was saved.`
      : $localize`:@@console.reauth.command-body:This command needs a sign-in made in the last 15 minutes. Nothing was sent.`,
  );

  protected dismiss(): void {
    if (this.open()) this.closed.emit();
  }
}
