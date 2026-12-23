// Asks before a navigation that would abandon an upload; staying holds the first focus.
import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  inject,
  output,
  signal,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';

@Component({
  selector: 'app-generation-leave-dialog',
  imports: [HlmButton, HlmDialogImports],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="opened() ? 'open' : 'closed'"
      [role]="'alertdialog'"
      [aria-label]="title"
      [autoFocus]="'[data-leave-stay]'"
      [closeOnOutsidePointerEvents]="false"
      [disableClose]="true"
      [restoreFocus]="false"
      (closed)="answered.emit(leaving)"
    >
      <hlm-dialog-content
        *hlmDialogPortal
        [showCloseButton]="false"
        data-leave-dialog
        class="min-w-0 wrap-anywhere"
        (keydown.escape)="escape($event)"
      >
        <header hlmDialogHeader>
          <h2 hlmDialogTitle>{{ title }}</h2>
          <p hlmDialogDescription i18n="@@authoring.generation.leave-description">
            The file has not finished uploading. Leaving now stops it, and the file has to be chosen
            again.
          </p>
        </header>
        <footer hlmDialogFooter class="gap-(--eg-space-3)">
          <button
            hlmBtn
            type="button"
            [variant]="'outline'"
            class="min-h-(--eg-control-touch)"
            data-leave-stay
            (click)="close(false)"
            i18n="@@authoring.generation.leave-stay"
          >
            Keep uploading
          </button>
          <button
            hlmBtn
            type="button"
            [variant]="'destructive'"
            class="min-h-(--eg-control-touch)"
            data-leave-confirm
            (click)="close(true)"
            i18n="@@authoring.generation.leave-confirm"
          >
            Stop upload and leave
          </button>
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class GenerationLeaveDialogComponent {
  private readonly document = inject(DOCUMENT);

  /** True when the user chose to leave. */
  readonly answered = output<boolean>();

  protected readonly title = $localize`:@@authoring.generation.leave-title:Stop the upload and leave?`;
  protected readonly opened = signal(true);
  protected leaving = false;
  private readonly opener =
    this.document.activeElement instanceof HTMLElement ? this.document.activeElement : null;

  constructor() {
    inject(DestroyRef).onDestroy(() =>
      queueMicrotask(() => {
        if (this.opener?.isConnected) this.opener.focus();
      }),
    );
  }

  protected close(leave: boolean): void {
    this.leaving = leave;
    this.opened.set(false);
  }

  protected escape(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    this.close(false);
  }
}
