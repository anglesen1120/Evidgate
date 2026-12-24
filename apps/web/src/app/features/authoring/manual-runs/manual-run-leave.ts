import { ChangeDetectionStrategy, Component, inject, Injectable } from '@angular/core';
import type { CanDeactivateFn } from '@angular/router';
import { BrnDialogRef } from '@spartan-ng/brain/dialog';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports, HlmDialogService } from '@evidgate/ui/dialog';
import { firstValueFrom } from 'rxjs';
import { RUN_LEAVE_COPY } from './manual-run.copy';

/** What the guard asks the run page: is anything typed, attached or unconfirmed? */
export interface UnsentWorkPage {
  hasUnsentWork(): boolean;
}

@Component({
  selector: 'app-manual-run-leave-dialog',
  imports: [HlmButton, HlmDialogImports],
  template: `
    <header hlmDialogHeader>
      <h2 hlmDialogTitle>{{ copy.title }}</h2>
      <p hlmDialogDescription>{{ copy.description }}</p>
    </header>
    <footer hlmDialogFooter>
      <button
        hlmBtn
        type="button"
        data-leave-stay
        class="min-h-(--eg-control-touch)"
        [variant]="'outline'"
        (click)="ref.close(false)"
      >
        {{ copy.stay }}
      </button>
      <button
        hlmBtn
        type="button"
        data-leave-discard
        class="min-h-(--eg-control-touch)"
        [variant]="'destructive'"
        (click)="ref.close(true)"
      >
        {{ copy.leave }}
      </button>
    </footer>
  `,
  host: { class: 'contents' },
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManualRunLeaveDialogComponent {
  protected readonly ref = inject<BrnDialogRef<boolean>>(BrnDialogRef);
  protected readonly copy = RUN_LEAVE_COPY;
}

/** Asks once; a second navigation while the question is open takes the same answer. */
@Injectable({ providedIn: 'root' })
export class ManualRunLeavePrompt {
  private readonly dialogs = inject(HlmDialogService);
  private pending: Promise<boolean> | null = null;

  ask(): Promise<boolean> {
    return (this.pending ??= this.open());
  }

  private async open(): Promise<boolean> {
    const ref = this.dialogs.open<boolean>(ManualRunLeaveDialogComponent, {
      role: 'alertdialog',
      autoFocus: '[data-leave-stay]',
      showCloseButton: false,
      size: 'md',
    });
    const leave = (await firstValueFrom(ref.closed$, { defaultValue: false })) === true;
    this.pending = null;
    return leave;
  }
}

/** Query changes of one run keep the page; only leaving it can lose the unsent work. */
export const manualRunLeaveGuard: CanDeactivateFn<UnsentWorkPage> = (page) =>
  page.hasUnsentWork() ? inject(ManualRunLeavePrompt).ask() : true;
