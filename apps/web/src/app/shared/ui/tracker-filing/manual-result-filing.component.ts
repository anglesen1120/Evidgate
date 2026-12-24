import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  effect,
  inject,
  input,
  output,
  untracked,
} from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { HlmDialogService } from '@evidgate/ui/dialog';
import type { BrnDialogRef } from '@spartan-ng/brain/dialog';
import { SessionStore } from '../../../core/session/session.store';
import { FilingAvailabilityStore } from '../../tracker-filing/filing-availability.store';
import { FilingEntryComponent } from './filing-entry.component';
import { openFilingDialog } from './filing.dialog';
import { trackerPageCommands } from './tracker-page-commands';

/** Where focus lands when the button that opened the dialog is gone or about to go. */
const FALLBACK_FOCUS_ID = 'manual-run-latest-title';

/**
 * The filing action of a manual case result. It stays on the screen whatever the result becomes, so
 * one connection read serves every failed result and an open dialog outlives its button.
 */
@Component({
  selector: 'app-manual-result-filing',
  imports: [FilingEntryComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'contents' },
  template: `
    @if (resultId() !== null) {
      <app-filing-entry (file)="open($event)" />
    }
  `,
})
export class ManualResultFilingComponent {
  private readonly availability = inject(FilingAvailabilityStore);
  private readonly session = inject(SessionStore);
  private readonly dialogs = inject(HlmDialogService);
  private readonly document = inject(DOCUMENT);
  private readonly destroyRef = inject(DestroyRef);

  /** The id of the failed result on screen, or null when there is none. */
  readonly resultId = input.required<string | null>();
  /** The result on screen is out of date. */
  readonly refresh = output();
  private dialog: BrnDialogRef<unknown> | null = null;

  constructor() {
    let requested = false;
    effect(() => {
      if (requested || this.resultId() === null) return;
      requested = true;
      untracked(() => this.availability.reload());
    });
    this.destroyRef.onDestroy(() => this.dialog?.close());
  }

  protected open(opener: HTMLElement): void {
    const projectId = this.availability.projectId();
    const manualResultId = this.resultId();
    if (!projectId || manualResultId === null) return;
    this.dialog = openFilingDialog(
      this.dialogs,
      {
        projectId,
        source: { kind: 'manual_result', manualResultId },
        connections: this.availability.connections(),
        integrations: trackerPageCommands(this.availability, this.session),
        returnFocus: opener,
        fallbackFocus: () => this.document.getElementById(FALLBACK_FOCUS_ID),
      },
      () => {
        if (!this.destroyRef.destroyed) this.refresh.emit();
      },
    );
  }
}
