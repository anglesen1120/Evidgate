import { NgComponentOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component } from '@angular/core';
import {
  HlmDialogFooter,
  HlmDialogHeader,
  HlmDialogService,
  HlmDialogTitle,
} from '@evidgate/ui/dialog';
import { type BrnDialogRef, injectBrnDialogContext } from '@spartan-ng/brain/dialog';
import { CopyableIdentifierComponent } from '../../values/copyable-identifier.component';
import { escapeFormatChars } from '../../values/ref-name-display';
import { RunFilesComponent } from '../../../run-files/run-files.component';
import { runValueLabel } from '../../../run/run-value-label';
import { preHealingFailureFor } from '../../../run/attempt-groups';
import type { AttemptRow } from '../../../run/attempt-summary';
import type { AttemptAction, AttemptFollowUp } from './attempt-action';

interface AttemptInspectorInput {
  readonly attempt: AttemptRow;
  readonly attempts: readonly AttemptRow[];
  readonly action?: AttemptAction | null;
  readonly runId?: string | null;
}

/** What the run page lends the inspector for the attempt action its route may provide. */
export interface AttemptInspectorPage {
  readonly action: AttemptAction | null;
  readonly runId: () => string | null;
  readonly refresh: () => void;
}

const TITLE = $localize`:@@shared.run.attempts.inspector:Attempt details`;

export function openAttemptInspector(
  dialogs: HlmDialogService,
  input: AttemptInspectorInput,
): BrnDialogRef<AttemptFollowUp> {
  return dialogs.open<AttemptFollowUp, AttemptInspectorInput>(AttemptInspectorDialog, {
    ariaLabel: TITLE,
    size: 'lg',
    restoreFocus: true,
    context: input,
  });
}

// Holds the open inspector, and what its action opened, so the page can close them on run change or
// destroy.
export class AttemptInspectorHandle {
  private readonly dialogs: HlmDialogService;
  private readonly page: AttemptInspectorPage | null;
  private ref: BrnDialogRef<AttemptFollowUp> | null = null;
  private followUp: { close(): void } | null = null;

  constructor(dialogs: HlmDialogService, page: AttemptInspectorPage | null = null) {
    this.dialogs = dialogs;
    this.page = page;
  }

  open(input: AttemptInspectorInput): void {
    this.close();
    const page = this.page;
    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    const ref = openAttemptInspector(this.dialogs, {
      ...input,
      action: page?.action ?? null,
      runId: page?.runId() ?? null,
    });
    this.ref = ref;
    ref.closed$.subscribe((followUp) => {
      if (!page || !followUp || this.ref !== ref) return;
      this.followUp = followUp(this.dialogs, opener, page.refresh);
    });
  }

  close(): void {
    this.ref?.close();
    this.ref = null;
    this.followUp?.close();
    this.followUp = null;
  }
}

@Component({
  selector: 'app-attempt-inspector',
  imports: [
    HlmDialogFooter,
    HlmDialogHeader,
    HlmDialogTitle,
    CopyableIdentifierComponent,
    NgComponentOutlet,
    RunFilesComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0 wrap-anywhere' },
  templateUrl: './attempt-inspector.dialog.html',
})
class AttemptInspectorDialog {
  private readonly context = injectBrnDialogContext<AttemptInspectorInput>();
  protected readonly attempt = this.context.attempt;
  protected readonly footer = this.context.action?.offered(this.attempt)
    ? this.context.action.footer
    : null;
  protected readonly runId = this.context.runId;
  protected readonly footerInputs = { runId: this.runId, attempt: this.attempt };
  // The endpoint pages attempts, so these are only the retries known on the current page.
  protected readonly chain = this.context.attempts
    .filter((row) => row.executionKey === this.attempt.executionKey)
    .sort((a, b) => a.attemptNo - b.attemptNo);
  protected readonly failure = preHealingFailureFor(this.chain);
  protected readonly display = escapeFormatChars;
  protected readonly statusLabel = runValueLabel;
  protected readonly copy = {
    title: TITLE,
    execution: $localize`:@@shared.run.attempts.execution:Execution`,
    attempt: $localize`:@@shared.run.attempts.attempt:Attempt`,
    attemptId: $localize`:@@shared.run.attempts.attempt-id:Attempt ID`,
    raw: $localize`:@@shared.run.attempts.raw:Raw status`,
    normalised: $localize`:@@shared.run.attempts.normalised:Normalised status`,
    chain: $localize`:@@shared.run.attempts.retry-chain:Retry chain on this page`,
    preHealing: $localize`:@@shared.run.attempts.pre-healing:Pre-healing failure`,
    candidate: $localize`:@@shared.run.attempts.candidate:Healing candidate`,
    shadow: $localize`:@@shared.run.attempts.shadow:Shadow evaluation`,
    official: $localize`:@@shared.run.attempts.official:Official evaluation`,
    files: $localize`:@@shared.run.attempts.files:Files`,
  };
}
