import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  output,
} from '@angular/core';

import type { ApiError } from '../../../core/http/api-error';
import { InlineFeedbackComponent, type InlineFeedbackTone } from '../../../shared/ui/states';
import { retryReady } from '../../../shared/time/retry-ready';
import type { ScriptAction, ScriptOutcome } from '../data/script-detail.store';
import { SCRIPT_DIALOG_COPY, SCRIPT_OUTCOME_COPY } from '../view/script-copy';
import { ACTION_LABELS, refusalSentence } from '../view/script-labels';

interface Message {
  readonly tone: InlineFeedbackTone;
  readonly title: string;
  readonly text: string;
  readonly requestId: string | null;
  /** Anything that leaves the screen out of date offers a reload; a success does not. */
  readonly reload: boolean;
}

function doneMessage(action: ScriptAction, changed: boolean): Omit<Message, 'requestId'> {
  const copy = SCRIPT_OUTCOME_COPY;
  const messages: Record<ScriptAction, readonly [string, string]> = {
    approve: [copy.approved, copy.approvedText],
    check: [copy.checked, changed ? copy.stateChanged : copy.stateKept],
    activate: [copy.activated, changed ? '' : copy.alreadyActive],
    retire: [copy.retired, changed ? '' : copy.alreadyRetired],
  };
  const [title, text] = messages[action];
  return { tone: 'success', title, text, reload: false };
}

function refusalText(error: ApiError): string {
  const copy = SCRIPT_OUTCOME_COPY;
  switch (error.kind) {
    case 'forbidden':
      return copy.forbidden;
    case 'unauthenticated':
      return copy.signedOut;
    case 'not_found':
      return copy.notFound;
    case 'rate_limited':
      return copy.rateLimited;
    case 'unavailable':
      return copy.unavailable;
    case 'idempotency_conflict':
      return copy.conflictingKey;
    default: {
      const reasons = error.details.map(refusalSentence).filter((line) => line !== null);
      return reasons.length > 0 ? reasons.join(' ') : error.message;
    }
  }
}

function messageFor(outcome: ScriptOutcome): Message {
  const copy = SCRIPT_OUTCOME_COPY;
  switch (outcome.kind) {
    case 'done':
      return { ...doneMessage(outcome.action, outcome.changed), requestId: null };
    case 'stale':
      return {
        tone: 'warning',
        title: copy.staleTitle,
        text: copy.staleText,
        requestId: outcome.error?.requestId ?? null,
        reload: true,
      };
    case 'unknown':
      return {
        tone: 'warning',
        title: copy.unknownTitle,
        text: copy.unknownText,
        requestId: outcome.error.requestId,
        reload: true,
      };
    case 'refused':
      return {
        tone: 'destructive',
        title: `${ACTION_LABELS[outcome.action]}: ${copy.refused}`,
        text: refusalText(outcome.error),
        requestId: outcome.error.requestId,
        reload: true,
      };
  }
}

/** What the last write came to. It takes focus, so the answer is seen and announced where it lands. */
@Component({
  selector: 'app-script-outcome',
  imports: [InlineFeedbackComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    class: 'block min-w-0 outline-offset-2',
    tabindex: '-1',
    '[attr.data-outcome]': 'outcome().kind',
  },
  template: `
    @let shown = message();
    <app-inline-feedback
      [tone]="shown.tone"
      [title]="shown.title"
      [description]="shown.text || undefined"
      [actionLabel]="shown.reload ? reloadLabel : undefined"
      [actionDisabled]="!ready()"
      (action)="reload.emit()"
    >
      @if (shown.requestId) {
        <p class="m-0 text-xs" data-request-id>
          {{ requestIdLabel }}: <code>{{ shown.requestId }}</code>
        </p>
      }
    </app-inline-feedback>
  `,
})
export class ScriptOutcomeComponent {
  readonly outcome = input.required<ScriptOutcome>();
  readonly reload = output<void>();

  protected readonly reloadLabel = SCRIPT_DIALOG_COPY.reload;
  protected readonly requestIdLabel = SCRIPT_OUTCOME_COPY.requestId;
  protected readonly message = computed(() => messageFor(this.outcome()));
  private readonly refusal = computed(() => {
    const outcome = this.outcome();
    return outcome.kind === 'done' ? null : outcome.error;
  });
  protected readonly ready = retryReady(this.refusal);

  constructor() {
    const host = inject<ElementRef<HTMLElement>>(ElementRef);
    afterRenderEffect(() => {
      this.outcome();
      host.nativeElement.focus();
    });
  }
}
