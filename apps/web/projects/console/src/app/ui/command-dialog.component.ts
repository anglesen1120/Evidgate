// A change the operator confirms before it is sent. Cancel holds the first focus; Cancel and Escape
// send nothing, and a click outside does not count as an answer.

import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';

@Component({
  selector: 'ops-command-dialog',
  imports: [HlmButton, HlmDialogImports],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="open() ? 'open' : 'closed'"
      [role]="'alertdialog'"
      [autoFocus]="'[data-cancel]'"
      [closeOnOutsidePointerEvents]="false"
      [restoreFocus]="false"
      [aria-modal]="true"
      (closed)="dismiss()"
    >
      <hlm-dialog-content
        *hlmDialogPortal
        [size]="'md'"
        [showCloseButton]="false"
        class="min-w-0 wrap-anywhere"
      >
        <hlm-dialog-header>
          <h2 hlmDialogTitle>{{ title() }}</h2>
        </hlm-dialog-header>
        <p hlmDialogDescription>{{ body() }}</p>
        <ng-content />
        <hlm-dialog-footer>
          <button
            type="button"
            hlmBtn
            data-cancel
            [variant]="'outline'"
            (click)="dismissed.emit()"
            i18n="@@console.reauth.cancel"
          >
            Cancel
          </button>
          <button
            type="button"
            hlmBtn
            [variant]="destructive() ? 'destructive' : 'default'"
            [disabled]="confirmDisabled()"
            (click)="confirmed.emit()"
          >
            {{ confirmLabel() }}
          </button>
        </hlm-dialog-footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class CommandDialogComponent {
  readonly open = input.required<boolean>();
  readonly title = input.required<string>();
  /** The consequence of confirming. */
  readonly body = input.required<string>();
  readonly confirmLabel = input.required<string>();
  readonly destructive = input(false);
  readonly confirmDisabled = input(false);
  readonly confirmed = output<void>();
  /** The consumer returns focus to the control that opened the dialog. */
  readonly dismissed = output<void>();

  protected dismiss(): void {
    if (this.open()) this.dismissed.emit();
  }
}
