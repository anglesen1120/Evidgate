import { ChangeDetectionStrategy, Component } from '@angular/core';
import { HlmDialogHeader, HlmDialogService, HlmDialogTitle } from '@evidgate/ui/dialog';
import { type BrnDialogRef, injectBrnDialogContext } from '@spartan-ng/brain/dialog';
import { CopyableIdentifierComponent } from '../../values/copyable-identifier.component';
import { escapeFormatChars } from '../../values/ref-name-display';
import { runValueLabel } from '../../../run/run-value-label';
import { preHealingFailureFor } from '../../../run/attempt-groups';
import type { AttemptRow } from '../../../run/attempt-summary';

interface AttemptInspectorInput {
  readonly attempt: AttemptRow;
  readonly attempts: readonly AttemptRow[];
}

const TITLE = $localize`:@@shared.run.attempts.inspector:Attempt details`;

export function openAttemptInspector(
  dialogs: HlmDialogService,
  input: AttemptInspectorInput,
): BrnDialogRef<unknown> {
  return dialogs.open(AttemptInspectorDialog, {
    ariaLabel: TITLE,
    size: 'lg',
    restoreFocus: true,
    context: input,
  });
}

// Holds the open inspector so the page can close it on run change or destroy.
export class AttemptInspectorHandle {
  private readonly dialogs: HlmDialogService;
  private ref: BrnDialogRef<unknown> | null = null;

  constructor(dialogs: HlmDialogService) {
    this.dialogs = dialogs;
  }

  open(input: AttemptInspectorInput): void {
    this.close();
    this.ref = openAttemptInspector(this.dialogs, input);
  }

  close(): void {
    this.ref?.close();
    this.ref = null;
  }
}

@Component({
  selector: 'app-attempt-inspector',
  imports: [HlmDialogHeader, HlmDialogTitle, CopyableIdentifierComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0 wrap-anywhere' },
  templateUrl: './attempt-inspector.dialog.html',
})
class AttemptInspectorDialog {
  private readonly context = injectBrnDialogContext<AttemptInspectorInput>();
  protected readonly attempt = this.context.attempt;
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
    raw: $localize`:@@shared.run.attempts.raw:Raw status`,
    normalised: $localize`:@@shared.run.attempts.normalised:Normalised status`,
    chain: $localize`:@@shared.run.attempts.retry-chain:Retry chain on this page`,
    preHealing: $localize`:@@shared.run.attempts.pre-healing:Pre-healing failure`,
    candidate: $localize`:@@shared.run.attempts.candidate:Healing candidate`,
    shadow: $localize`:@@shared.run.attempts.shadow:Shadow evaluation`,
    official: $localize`:@@shared.run.attempts.official:Official evaluation`,
  };
}
