import { DOCUMENT } from '@angular/common';
import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  Injector,
  linkedSignal,
  signal,
  viewChild,
} from '@angular/core';
import type { HealingOptInView } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardContent, HlmCardHeader, HlmCardTitle } from '@evidgate/ui/card';
import { HlmCheckbox } from '@evidgate/ui/checkbox';

import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import {
  StatusPillComponent,
  type StatusTone,
} from '../../../shared/ui/chips/status-pill.component';
import { RetryAfterComponent } from '../../../shared/ui/conflict';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { AiConsentWithdrawDialogComponent } from './ai-consent-withdraw-dialog.component';
import {
  consentedProjects,
  consentFailureText,
  consentRequestIdText,
  type ConsentView,
} from './ai-consent.model';
import { AiConsentStore } from './ai-consent.store';

interface Pill {
  readonly tone: StatusTone;
  readonly label: string;
}

function excludes(row: HealingOptInView, project: string | undefined): boolean {
  const projects = consentedProjects(row.scope);
  return projects !== null && (project === undefined || !projects.includes(project));
}

function statusPill(view: ConsentView, currentProject: string | undefined): Pill | null {
  switch (view.kind) {
    case 'loading':
    case 'error':
      return null;
    case 'restricted':
      return {
        tone: 'neutral',
        label: $localize`:@@authoring.ai-consent.pill-admins:Admins only`,
      };
    case 'unconfigured':
      return {
        tone: 'neutral',
        label: $localize`:@@authoring.ai-consent.pill-unconfigured:Not configured`,
      };
    case 'active':
      return excludes(view.row, currentProject)
        ? {
            tone: 'neutral',
            label: $localize`:@@authoring.ai-consent.pill-off-project:AI is off for this project`,
          }
        : { tone: 'success', label: $localize`:@@authoring.ai-consent.pill-on:AI is on` };
    case 'offer':
    case 'manual':
      return view.pending === null
        ? { tone: 'neutral', label: $localize`:@@authoring.ai-consent.pill-off:AI is off` }
        : {
            tone: 'warning',
            label: $localize`:@@authoring.ai-consent.pill-waiting:Awaiting approval`,
          };
  }
}

function scopeText(row: HealingOptInView, currentProject: string | undefined): string {
  const projects = consentedProjects(row.scope);
  if (projects === null) return $localize`:@@authoring.ai-consent.scope-all:All projects`;
  const count = projects.length;
  return excludes(row, currentProject)
    ? $localize`:@@authoring.ai-consent.scope-excluded:Selected projects: ${count}:count:, not this one`
    : $localize`:@@authoring.ai-consent.scope-included:Selected projects: ${count}:count:, including this one`;
}

/** The organization's consent to send test content to the AI provider, and the actions on it. */
@Component({
  selector: 'app-ai-consent-card',
  imports: [
    AbsoluteTimeComponent,
    AiConsentWithdrawDialogComponent,
    HlmButton,
    HlmCardContent,
    HlmCardHeader,
    HlmCardTitle,
    HlmCheckbox,
    InlineFeedbackComponent,
    RequestStateComponent,
    RetryAfterComponent,
    StatusPillComponent,
  ],
  providers: [AiConsentStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './ai-consent-card.component.html',
})
export class AiConsentCardComponent {
  protected readonly store = inject(AiConsentStore);
  private readonly document = inject(DOCUMENT);
  private readonly injector = inject(Injector);
  private readonly status = viewChild.required<ElementRef<HTMLElement>>('status');

  /** What the statements were confirmed for: another organization or destination asks again. */
  private readonly confirmedFor = computed(
    () => `${this.store.session.currentOrg()?.id} ${this.provider()}`,
  );
  protected readonly testData = linkedSignal({
    source: this.confirmedFor,
    computation: () => false,
  });
  protected readonly soleMember = linkedSignal({
    source: this.confirmedFor,
    computation: () => false,
  });
  /** Another member's request: this member approves it and claims nothing about being alone. */
  protected readonly byOther = computed(() => {
    const view = this.store.view();
    return view.kind === 'offer' && view.byOther;
  });
  protected readonly acknowledged = computed(
    () => this.testData() && (this.byOther() || this.soleMember()),
  );
  /** The id of the consent whose withdrawal is being confirmed. */
  protected readonly withdrawing = signal<string | null>(null);

  protected readonly pill = computed(() =>
    statusPill(this.store.view(), this.store.session.currentProject()?.id),
  );
  protected readonly requestStatus = computed(() => {
    const kind = this.store.view().kind;
    return kind === 'loading' || kind === 'error' ? kind : 'ready';
  });
  protected readonly provider = computed((): string => {
    const view = this.store.view();
    return 'provider' in view ? escapeFormatChars(view.provider) : '';
  });
  /** How many projects an open request names, when it does not cover them all. */
  protected readonly pendingProjects = computed(() => {
    const view = this.store.view();
    if ((view.kind !== 'offer' && view.kind !== 'manual') || view.pending === null) return null;
    return consentedProjects(view.pending.scope)?.length ?? null;
  });
  protected readonly facts = computed(() => {
    const view = this.store.view();
    if (view.kind !== 'active') return null;
    const row = view.row;
    const me = this.store.myId();
    const sole = row.mode === 'sole_member';
    let who: string | null = null;
    if (me !== null && row.approved_by === me) {
      who = sole
        ? $localize`:@@authoring.ai-consent.who-you:You`
        : $localize`:@@authoring.ai-consent.who-approved:You approved it`;
    } else if (me !== null && row.requested_by === me) {
      who = $localize`:@@authoring.ai-consent.who-requested:You requested it`;
    }
    return {
      id: row.id,
      sole,
      who,
      approvedAt: row.approved_at,
      scope: scopeText(row, this.store.session.currentProject()?.id),
    };
  });
  /** The wait panel, while there is still something to retry here. */
  protected readonly retryPanel = computed(() =>
    this.store.view().kind === 'offer' && this.store.viewport.canMutate()
      ? this.store.throttled()
      : null,
  );
  /** The note under every state that leaves AI off. */
  protected readonly showManualNote = computed(() => {
    const kind = this.store.view().kind;
    return kind === 'offer' || kind === 'manual' || kind === 'unconfigured' || kind === 'error';
  });
  protected readonly failureText = consentFailureText;
  protected readonly requestIdText = consentRequestIdText;

  protected async turnOn(): Promise<void> {
    if (!this.acknowledged()) return;
    await this.store.turnOn();
    // Used up: a consent withdrawn later has to be confirmed again, not found already ticked.
    if (this.store.view().kind === 'active') {
      this.testData.set(false);
      this.soleMember.set(false);
    }
    this.keepFocus();
  }

  protected withdrawClosed(focusLost: boolean): void {
    this.withdrawing.set(null);
    this.store.clearFailure();
    if (focusLost) this.keepFocus();
  }

  /** The action removes its own control; its outcome is in the status line, so focus goes there. */
  private keepFocus(): void {
    afterNextRender(
      () => {
        const active = this.document.activeElement;
        if (active === null || active === this.document.body) this.status().nativeElement.focus();
      },
      { injector: this.injector },
    );
  }
}
