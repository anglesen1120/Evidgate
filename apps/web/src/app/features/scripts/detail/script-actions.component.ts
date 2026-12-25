import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';

import type { ScriptAction } from '../data/script-detail.store';
import type { ScriptDetail, ScriptRetireReason } from '../data/script-model';
import { SCRIPT_ACTION_COPY } from '../view/script-copy';
import { ACTION_LABELS, LINT_BADGES, RETIRE_REASONS } from '../view/script-labels';

const REASONS: readonly ScriptRetireReason[] = [
  'superseded',
  'obsolete_case',
  'replaced_by_new_generation',
  'withdrawn',
];

type Confirming = 'approve' | 'retire' | null;

/**
 * The writes the served facts allow. The browser decides no verdict: the server refuses an approval
 * or activation, and its reasons are shown. Approve and retire ask once before they are sent.
 */
@Component({
  selector: 'app-script-actions',
  imports: [HlmButton, HlmDialogImports, HlmLabel, HlmSelectImports],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'contents' },
  template: `
    @if (pending()) {
      <p class="m-0 self-center text-sm text-muted-foreground max-md:col-span-2" role="status">
        {{ copy.pending }}
      </p>
    }
    @if (canCheck()) {
      <button
        hlmBtn
        type="button"
        [attr.data-action]="'check'"
        class="max-md:min-h-(--eg-control-touch)"
        [variant]="'outline'"
        [disabled]="pending() !== null"
        (click)="check.emit()"
      >
        {{ labels.check }}
      </button>
    }
    @if (canRetire()) {
      <button
        hlmBtn
        type="button"
        [attr.data-action]="'retire'"
        class="max-md:min-h-(--eg-control-touch)"
        [variant]="'destructive'"
        [disabled]="pending() !== null"
        (click)="ask('retire')"
      >
        {{ labels.retire }}
      </button>
    }
    @if (canActivate()) {
      <button
        hlmBtn
        type="button"
        [attr.data-action]="'activate'"
        class="max-md:min-h-(--eg-control-touch)"
        [variant]="offersApprove() ? 'outline' : 'default'"
        [disabled]="pending() !== null"
        (click)="activate.emit()"
      >
        {{ labels.activate }}
      </button>
    }
    @if (offersApprove()) {
      @if (!approvable()) {
        <p
          id="script-approve-hint"
          class="m-0 self-center text-xs text-muted-foreground max-md:col-span-2"
        >
          {{ sourceStale() ? copy.staleSource : copy.needSource }}
        </p>
      }
      <button
        hlmBtn
        type="button"
        [attr.data-action]="'approve'"
        class="max-md:min-h-(--eg-control-touch)"
        [disabled]="pending() !== null || !approvable()"
        [attr.aria-describedby]="approvable() ? null : 'script-approve-hint'"
        (click)="ask('approve')"
      >
        {{ labels.approve }}
      </button>
    }

    @if (confirming(); as kind) {
      <hlm-dialog
        [state]="'open'"
        [role]="'alertdialog'"
        [aria-modal]="true"
        [autoFocus]="'[data-confirm-cancel]'"
        [closeOnOutsidePointerEvents]="false"
        [aria-labelledby]="'script-confirm-title'"
        (closed)="confirming.set(null)"
      >
        <hlm-dialog-content
          *hlmDialogPortal
          [showCloseButton]="false"
          [size]="'md'"
          class="wrap-anywhere"
          data-script-confirm
        >
          <header hlmDialogHeader>
            <h2 hlmDialogTitle id="script-confirm-title">
              {{ kind === 'approve' ? copy.approveTitle : copy.retireTitle }}
            </h2>
          </header>
          @if (kind === 'approve') {
            <p class="m-0 text-sm" data-approve-warning>{{ copy.approveText }}</p>
            @if (script().lint_state === 'unavailable') {
              <p class="m-0 text-sm font-semibold" data-approve-no-lint>{{ copy.approveNoLint }}</p>
            }
            <p class="m-0 text-sm text-muted-foreground">
              {{ lintLabel() }} · {{ copy.unbound }}: {{ unbound() }}
            </p>
          } @else {
            <p class="m-0 text-sm">{{ copy.retireText }}</p>
            <div class="grid min-w-0 gap-(--eg-space-1)">
              <label hlmLabel for="script-retire-reason">{{ copy.retireReason }}</label>
              <hlm-select
                [value]="reason()"
                [itemToString]="reasonLabel"
                (valueChange)="choose($event)"
              >
                <hlm-select-trigger
                  class="w-full min-w-0 max-md:min-h-(--eg-control-touch)"
                  [buttonId]="'script-retire-reason'"
                >
                  <hlm-select-value [placeholder]="copy.retireChoose" />
                </hlm-select-trigger>
                <hlm-select-content *hlmSelectPortal [aria-label]="copy.retireReason">
                  @for (value of reasons; track value) {
                    <hlm-select-item [value]="value">{{ reasonLabel(value) }}</hlm-select-item>
                  }
                </hlm-select-content>
              </hlm-select>
            </div>
          }
          <footer hlmDialogFooter>
            <button
              hlmBtn
              type="button"
              data-confirm-cancel
              class="max-md:min-h-(--eg-control-touch)"
              [variant]="'outline'"
              (click)="confirming.set(null)"
            >
              {{ copy.cancel }}
            </button>
            <button
              hlmBtn
              type="button"
              data-confirm-submit
              class="max-md:min-h-(--eg-control-touch)"
              [variant]="kind === 'retire' ? 'destructive' : 'default'"
              [disabled]="kind === 'retire' && reason() === null"
              (click)="submit(kind)"
            >
              {{ kind === 'approve' ? copy.approveSubmit : copy.retireSubmit }}
            </button>
          </footer>
        </hlm-dialog-content>
      </hlm-dialog>
    }
  `,
})
export class ScriptActionsComponent {
  readonly script = input.required<ScriptDetail>();
  /** The source on screen is the stored one, so an approval can quote it. */
  readonly approvable = input.required<boolean>();
  /** The source on screen is of an earlier read, so showing it again is not the way out. */
  readonly sourceStale = input.required<boolean>();
  readonly pending = input.required<ScriptAction | null>();
  readonly approve = output<void>();
  readonly check = output<void>();
  readonly activate = output<void>();
  readonly retire = output<ScriptRetireReason>();

  protected readonly copy = SCRIPT_ACTION_COPY;
  protected readonly labels = ACTION_LABELS;
  protected readonly reasons = REASONS;
  protected readonly confirming = signal<Confirming>(null);
  protected readonly reason = signal<ScriptRetireReason | null>(null);
  protected readonly offersApprove = computed(
    () => this.script().revision.state === 'none' && this.script().state !== 'retired',
  );
  protected readonly canCheck = computed(() => this.script().state !== 'retired');
  protected readonly canActivate = computed(() => ['draft', 'flaky'].includes(this.script().state));
  protected readonly canRetire = computed(() => this.script().state === 'flaky');
  protected readonly lintLabel = computed(() => LINT_BADGES[this.script().lint_state].label);
  protected readonly unbound = computed(
    () => this.script().steps.filter((step) => step.binding_state === 'unbound').length,
  );

  protected readonly reasonLabel = (value: unknown): string => {
    const reason = REASONS.find((candidate) => candidate === value);
    return reason ? RETIRE_REASONS[reason] : this.copy.retireChoose;
  };

  protected choose(value: unknown): void {
    this.reason.set(REASONS.find((candidate) => candidate === value) ?? null);
  }

  protected ask(kind: 'approve' | 'retire'): void {
    this.reason.set(null);
    this.confirming.set(kind);
  }

  protected submit(kind: 'approve' | 'retire'): void {
    this.confirming.set(null);
    if (kind === 'approve') {
      this.approve.emit();
      return;
    }
    const reason = this.reason();
    if (reason !== null) this.retire.emit(reason);
  }
}
