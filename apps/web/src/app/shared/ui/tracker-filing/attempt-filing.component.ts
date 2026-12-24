// The filing action of a failed automated attempt, rendered in the attempt inspector's footer. A
// route provides `ATTEMPT_FILING_PROVIDER` to offer it; nothing else imports this file.
import { ChangeDetectionStrategy, Component, inject, input, type Provider } from '@angular/core';
import { BrnDialogRef } from '@spartan-ng/brain/dialog';
import { SessionStore } from '../../../core/session/session.store';
import type { AttemptRow } from '../../run/attempt-summary';
import {
  FilingAvailabilityStore,
  TRACKER_CREATE_ISSUE,
} from '../../tracker-filing/filing-availability.store';
import {
  ATTEMPT_ACTION,
  type AttemptAction,
  type AttemptFollowUp,
} from '../run/attempts/attempt-action';
import { FilingEntryComponent } from './filing-entry.component';
import { openFilingDialog } from './filing.dialog';
import { trackerPageCommands } from './tracker-page-commands';

const FAILED_STATUSES: Readonly<Record<string, true>> = {
  failed: true,
  timed_out: true,
  error: true,
};

@Component({
  selector: 'app-attempt-filing',
  imports: [FilingEntryComponent],
  providers: [FilingAvailabilityStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  template: `<app-filing-entry (file)="file()" />`,
})
class AttemptFilingComponent {
  private readonly availability = inject(FilingAvailabilityStore);
  private readonly session = inject(SessionStore);
  private readonly inspector = inject<BrnDialogRef<AttemptFollowUp>>(BrnDialogRef);

  readonly runId = input.required<string>();
  readonly attempt = input.required<AttemptRow>();

  constructor() {
    this.availability.reload();
  }

  /** The inspector closes first: the filing dialog is never stacked on it. */
  protected file(): void {
    const projectId = this.availability.projectId();
    if (!projectId) return;
    const { executionKey, attemptNo } = this.attempt();
    const input = {
      projectId,
      source: { kind: 'attempt', runId: this.runId(), executionKey, attemptNo },
      connections: this.availability.connections(),
      integrations: trackerPageCommands(this.availability, this.session),
    } as const;
    this.inspector.close((dialogs, returnFocus, refresh) =>
      openFilingDialog(
        dialogs,
        { ...input, returnFocus, fallbackFocus: () => returnFocus?.closest('main') ?? null },
        refresh,
      ),
    );
  }
}

export const ATTEMPT_FILING_PROVIDER: Provider = {
  provide: ATTEMPT_ACTION,
  useFactory: (): AttemptAction => {
    const session = inject(SessionStore);
    return {
      footer: AttemptFilingComponent,
      offered: (attempt) =>
        session.has(TRACKER_CREATE_ISSUE) && FAILED_STATUSES[attempt.normalisedStatus] === true,
    };
  },
};
