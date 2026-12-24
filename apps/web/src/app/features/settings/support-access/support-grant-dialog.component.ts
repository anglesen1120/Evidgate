import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  ElementRef,
  inject,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { map, of, startWith, timer } from 'rxjs';
import { HlmAlertImports } from '@evidgate/ui/alert';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { createIntent, type Intent } from '../../../core/http/intent';
import { SessionStore } from '../../../core/session/session.store';
import { clampTimerDelay } from '../../../shared/time/timer-delay';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import {
  allowsAction,
  decisionErrorText,
  RELOAD_REQUESTS,
  type SupportAction,
} from './support-access.copy';
import { SupportAccessStore } from './support-access.store';
import { SupportGrantFactsComponent } from './support-grant-facts.component';

const DECISIONS = {
  approve: {
    title: $localize`:@@settings.support.approve-title:Approve support access?`,
    description: $localize`:@@settings.support.approve-description:Check who asks, which projects and what they can do. Access lasts until the time shown or until you revoke it.`,
    submit: $localize`:@@settings.support.approve-submit:Approve access`,
    variant: 'default',
  },
  revoke: {
    title: $localize`:@@settings.support.revoke-title:Revoke support access?`,
    description: $localize`:@@settings.support.revoke-description:Evidgate support loses the access below. A revoked request cannot be approved again.`,
    submit: $localize`:@@settings.support.revoke-submit:Revoke access`,
    variant: 'destructive',
  },
} as const;

export interface DecisionClosed {
  readonly grantId: string;
  /** The control that opened the dialog; `null` when the decision succeeded and it is going away. */
  readonly opener: HTMLElement | null;
}

@Component({
  selector: 'app-support-grant-dialog',
  imports: [
    HlmAlertImports,
    HlmButton,
    HlmDialogImports,
    RetryAfterComponent,
    SupportGrantFactsComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <hlm-dialog
      [state]="opened() ? 'open' : 'closed'"
      [role]="'alertdialog'"
      [closeOnOutsidePointerEvents]="false"
      [disableClose]="true"
      [restoreFocus]="false"
      [aria-modal]="true"
      [aria-label]="copy().title"
      [autoFocus]="'[data-support-cancel]'"
    >
      <hlm-dialog-content
        *hlmDialogPortal
        [attr.data-support-dialog]="action()"
        [showCloseButton]="false"
        [size]="'lg'"
        class="wrap-anywhere [&_p]:m-0 [&_code]:font-mono"
        (keydown.escape)="cancel($event)"
      >
        <header hlmDialogHeader>
          <h2 hlmDialogTitle>{{ copy().title }}</h2>
        </header>
        <div class="dialog-body grid min-w-0 gap-4 text-sm" [attr.aria-busy]="store.busy()">
          <p hlmDialogDescription>{{ copy().description }}</p>
          @if (grant(); as grant) {
            <app-support-grant-facts
              [grant]="grant"
              [organization]="session.currentOrg()?.name ?? null"
              [copyable]="false"
            />
            @if (!actionable()) {
              <p role="status" data-support-stale i18n="@@settings.support.stale">
                This request has changed and this action is no longer available.
              </p>
            }
          }
          @if (store.decisionError(); as error) {
            <div
              #errorSummary
              hlmAlert
              [variant]="'destructive'"
              class="grid justify-items-start gap-2"
              data-support-error
              role="group"
              tabindex="-1"
              aria-labelledby="support-error-message"
            >
              <p id="support-error-message">{{ errorText(error) }}</p>
              <code data-support-error-code>{{ error.code }}</code>
              <button
                hlmBtn
                type="button"
                [variant]="'outline'"
                [size]="'sm'"
                data-support-reload
                (click)="store.reload()"
              >
                {{ reloadLabel }}
              </button>
            </div>
            @if (error.kind === 'rate_limited' || error.kind === 'unavailable') {
              <app-retry-after
                [kind]="error.kind"
                [retryAfterSeconds]="error.retryAfterSeconds"
                [retryEligible]="canSubmit() && error.retryable"
                [busy]="store.busy()"
                [code]="error.code"
                [requestId]="error.requestId"
                (retry)="submit()"
              />
            }
          }
        </div>
        <footer hlmDialogFooter class="mt-4">
          <button
            hlmBtn
            type="button"
            [variant]="'outline'"
            data-support-cancel
            [disabled]="store.busy()"
            (click)="cancelled()"
            i18n="@@settings.support.cancel"
          >
            Cancel
          </button>
          <button
            hlmBtn
            type="button"
            [variant]="copy().variant"
            data-support-submit
            [disabled]="!canSubmit()"
            (click)="submit()"
          >
            {{ store.busy() ? submitting : copy().submit }}
          </button>
        </footer>
      </hlm-dialog-content>
    </hlm-dialog>
  `,
})
export class SupportGrantDialogComponent {
  protected readonly store = inject(SupportAccessStore);
  protected readonly session = inject(SessionStore);
  private readonly viewport = inject(NarrowMutationPolicy);
  readonly completed = output<SupportAction>();
  readonly closed = output<DecisionClosed>();
  protected readonly errorText = decisionErrorText;
  protected readonly reloadLabel = RELOAD_REQUESTS;
  protected readonly submitting = $localize`:@@settings.support.submitting:Sending…`;
  protected readonly opened = signal(false);
  private readonly target = signal<{ id: string; action: SupportAction } | null>(null);
  protected readonly action = computed(() => this.target()?.action ?? 'approve');
  protected readonly copy = computed(() => DECISIONS[this.action()]);
  /** Held by id, so a reload shows the record as it is now rather than as it was when opened. */
  protected readonly grant = computed(
    () => this.store.rows().find((row) => row.id === this.target()?.id) ?? null,
  );
  protected readonly actionable = computed(() => {
    const grant = this.grant();
    return grant !== null && allowsAction(grant, this.action());
  });
  private readonly waitOver = rxResource({
    params: () => this.store.decisionError(),
    stream: ({ params }) =>
      params?.retryAfterSeconds && params.retryAfterSeconds > 0
        ? timer(clampTimerDelay(params.retryAfterSeconds * 1000)).pipe(
            map(() => true),
            startWith(false),
          )
        : of(true),
  });
  protected readonly canSubmit = computed(
    () =>
      this.actionable() &&
      !this.store.busy() &&
      this.waitOver.value() === true &&
      this.viewport.canMutate() &&
      this.session.has('support:approve'),
  );
  private opener: HTMLElement | null = null;
  private intent: Intent | null = null;
  private readonly errorSummary = viewChild<ElementRef<HTMLElement>>('errorSummary');

  constructor() {
    afterRenderEffect(() => this.errorSummary()?.nativeElement.focus());
    // The dialog outlives reloads; it closes only once the served list no longer holds its record.
    effect(() => {
      if (this.opened() && this.store.phase() === 'ready' && this.grant() === null)
        this.close(null);
    });
  }

  open(grantId: string, action: SupportAction, opener: HTMLElement): void {
    if (!this.session.has('support:approve') || this.store.busy()) return;
    this.store.clearDecision();
    this.opener = opener;
    this.intent = null;
    this.target.set({ id: grantId, action });
    this.opened.set(true);
  }

  protected cancel(event: Event): void {
    event.preventDefault();
    this.cancelled();
  }

  /** Refused while a decision is in flight: its refusal or unknown outcome is shown only here. */
  protected cancelled(): void {
    if (!this.store.busy()) this.close(this.opener);
  }

  protected async submit(): Promise<void> {
    const grant = this.grant();
    if (!this.opened() || !grant || !this.canSubmit() || !this.viewport.allowsMutation()) return;
    this.intent ??= createIntent();
    const action = this.action();
    if (await this.store.decide(action, grant.id, this.intent)) {
      this.completed.emit(action);
      if (this.opened()) this.close(null);
      return;
    }
    // The server saw this key with another request: the next attempt is a new action.
    if (this.store.decisionError()?.kind === 'idempotency_conflict') this.intent = null;
  }

  private close(opener: HTMLElement | null): void {
    const target = this.target();
    this.opened.set(false);
    this.intent = null;
    this.opener = null;
    if (target) this.closed.emit({ grantId: target.id, opener });
  }
}
