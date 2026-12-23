// The last step before an AI action: the exact facts of the estimate, a Cancel that holds the
// first focus and a confirm that is the only way a generation is ever requested.
import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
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
import { GenerationFactsComponent } from './generation-facts.component';
import { GenerationFlowStore } from './generation-flow.store';

@Component({
  selector: 'app-generation-preflight-dialog',
  imports: [HlmButton, HlmDialogImports, GenerationFactsComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="opened() ? 'open' : 'closed'"
      [role]="'alertdialog'"
      [aria-label]="title()"
      [autoFocus]="'[data-preflight-cancel]'"
      [closeOnOutsidePointerEvents]="false"
      [disableClose]="true"
      [restoreFocus]="false"
      (closed)="dismissed.emit()"
    >
      <hlm-dialog-content
        *hlmDialogPortal
        [showCloseButton]="false"
        data-preflight-dialog
        class="max-h-[calc(100dvh-var(--eg-space-10))] min-w-0 overflow-y-auto wrap-anywhere"
        (keydown.escape)="escape($event)"
      >
        <header hlmDialogHeader>
          <h2 hlmDialogTitle>{{ title() }}</h2>
          <p hlmDialogDescription i18n="@@authoring.generation.preflight-description">
            Check the estimate, balance, opt-in and permission before the AI action runs.
          </p>
        </header>
        <app-generation-facts />
        <footer hlmDialogFooter class="gap-(--eg-space-3)">
          <button
            hlmBtn
            type="button"
            [variant]="'outline'"
            class="min-h-(--eg-control-touch)"
            data-preflight-cancel
            (click)="close()"
            i18n="@@authoring.generation.preflight-cancel"
          >
            Cancel
          </button>
          <button
            hlmBtn
            type="button"
            class="min-h-(--eg-control-touch)"
            data-preflight-confirm
            [disabled]="!flow.canConfirm()"
            (click)="confirm()"
          >
            {{ confirmLabel() }}
          </button>
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class GenerationPreflightDialogComponent {
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);
  private readonly policy = inject(NarrowMutationPolicy);
  protected readonly flow = inject(GenerationFlowStore);

  readonly confirmed = output<void>();
  readonly dismissed = output<void>();

  protected readonly opened = signal(true);
  protected readonly title = computed(() =>
    this.flow.outputKind() === 'checklist'
      ? $localize`:@@authoring.generation.preflight-checklist:Confirm before generating the checklist`
      : $localize`:@@authoring.generation.preflight-cases:Confirm before generating test cases`,
  );
  protected readonly confirmLabel = computed(() =>
    this.flow.outputKind() === 'checklist'
      ? $localize`:@@authoring.generation.confirm-checklist:Confirm and generate checklist`
      : $localize`:@@authoring.generation.confirm-cases:Confirm and generate test cases`,
  );
  private readonly opener =
    this.document.activeElement instanceof HTMLElement ? this.document.activeElement : null;

  constructor() {
    // A narrowed viewport withdraws the unsubmitted confirmation without any request.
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
    if (!this.opened() || !this.policy.allowsMutation() || !this.flow.canConfirm()) return;
    this.close();
    this.confirmed.emit();
  }
}
