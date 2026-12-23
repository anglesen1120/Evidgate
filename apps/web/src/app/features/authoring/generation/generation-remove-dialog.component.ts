// Confirms removing the attached file; keeping it holds the first focus.
import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';

import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';

@Component({
  selector: 'app-generation-remove-dialog',
  imports: [HlmButton, HlmDialogImports],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="opened() ? 'open' : 'closed'"
      [role]="'alertdialog'"
      [aria-label]="title"
      [autoFocus]="'[data-remove-keep]'"
      [closeOnOutsidePointerEvents]="false"
      [disableClose]="true"
      [restoreFocus]="false"
      (closed)="remove ? confirmed.emit() : dismissed.emit()"
    >
      <hlm-dialog-content
        *hlmDialogPortal
        [showCloseButton]="false"
        data-remove-dialog
        class="min-w-0 wrap-anywhere"
        (keydown.escape)="escape($event)"
      >
        <header hlmDialogHeader>
          <h2 hlmDialogTitle>{{ title }}</h2>
          <p hlmDialogDescription i18n="@@authoring.generation.remove-description">
            The file is taken out of this request. The requirement text is kept.
          </p>
          <p class="m-0 text-sm font-medium">
            <bdi>{{ fileName() }}</bdi>
          </p>
        </header>
        <footer hlmDialogFooter class="gap-(--eg-space-3)">
          <button
            hlmBtn
            type="button"
            [variant]="'outline'"
            class="min-h-(--eg-control-touch)"
            data-remove-keep
            (click)="close(false)"
            i18n="@@authoring.generation.remove-keep"
          >
            Keep file
          </button>
          <button
            hlmBtn
            type="button"
            [variant]="'destructive'"
            class="min-h-(--eg-control-touch)"
            data-remove-confirm
            (click)="close(true)"
            i18n="@@authoring.generation.remove-confirm"
          >
            Remove file
          </button>
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class GenerationRemoveDialogComponent {
  private readonly document = inject(DOCUMENT);
  private readonly policy = inject(NarrowMutationPolicy);

  readonly fileName = input.required<string>();
  readonly confirmed = output<void>();
  readonly dismissed = output<void>();

  protected readonly title = $localize`:@@authoring.generation.remove-title:Remove this file?`;
  protected readonly opened = signal(true);
  protected remove = false;
  private readonly opener =
    this.document.activeElement instanceof HTMLElement ? this.document.activeElement : null;

  constructor() {
    effect(() => {
      if (this.policy.canMutate()) return;
      untracked(() => this.close(false));
    });
    inject(DestroyRef).onDestroy(() =>
      queueMicrotask(() => {
        if (this.opener?.isConnected) this.opener.focus();
      }),
    );
  }

  protected close(remove: boolean): void {
    this.remove = remove;
    this.opened.set(false);
  }

  protected escape(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    this.close(false);
  }
}
