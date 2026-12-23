// Confirms cancelling a queued or running generation; keeping it running holds the first focus.
import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  effect,
  inject,
  output,
  signal,
  untracked,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';

import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';

@Component({
  selector: 'app-generation-cancel-dialog',
  imports: [HlmButton, HlmDialogImports],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="opened() ? 'open' : 'closed'"
      [role]="'alertdialog'"
      [aria-label]="title"
      [autoFocus]="'[data-cancel-keep]'"
      [closeOnOutsidePointerEvents]="false"
      [disableClose]="true"
      [restoreFocus]="false"
      (closed)="dismissed.emit()"
    >
      <hlm-dialog-content
        *hlmDialogPortal
        [showCloseButton]="false"
        data-cancel-dialog
        class="min-w-0 wrap-anywhere"
        (keydown.escape)="escape($event)"
      >
        <header hlmDialogHeader>
          <h2 hlmDialogTitle>{{ title }}</h2>
          <p hlmDialogDescription i18n="@@authoring.generation.cancel-description">
            A canceled generation does not restart. A new one needs a new credit estimate.
          </p>
        </header>
        <footer hlmDialogFooter class="gap-(--eg-space-3)">
          <button
            hlmBtn
            type="button"
            [variant]="'outline'"
            class="min-h-(--eg-control-touch)"
            data-cancel-keep
            (click)="close()"
            i18n="@@authoring.generation.cancel-keep"
          >
            Keep running
          </button>
          <button
            hlmBtn
            type="button"
            [variant]="'destructive'"
            class="min-h-(--eg-control-touch)"
            data-cancel-confirm
            (click)="confirm()"
            i18n="@@authoring.generation.cancel-confirm"
          >
            Cancel generation
          </button>
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class GenerationCancelDialogComponent {
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  private readonly policy = inject(NarrowMutationPolicy);

  readonly confirmed = output<void>();
  readonly dismissed = output<void>();

  protected readonly title = $localize`:@@authoring.generation.cancel-title:Cancel this generation?`;
  protected readonly opened = signal(true);
  private readonly opener =
    this.document.activeElement instanceof HTMLElement ? this.document.activeElement : null;

  constructor() {
    effect(() => {
      if (this.policy.canMutate()) return;
      untracked(() => this.close());
    });
    this.destroyRef.onDestroy(() =>
      queueMicrotask(() => {
        if (this.opener?.isConnected) this.opener.focus();
      }),
    );
  }

  protected close(): void {
    this.opened.set(false);
  }

  protected escape(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    this.close();
  }

  protected confirm(): void {
    if (!this.opened() || !this.policy.allowsMutation()) return;
    this.close();
    this.confirmed.emit();
  }
}
