import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  ElementRef,
  inject,
  Injector,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import type { CaseDto, CaseImportMappingDto, ResolveCaseImportMappingRequest } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';

import { createRetryAfterWait } from '../../../core/http/retry';
import { SessionStore } from '../../../core/session/session.store';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { StatusPillComponent } from '../../../shared/ui/chips/status-pill.component';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { isDecidable } from '../../../core/data/case-import-mappings-data.service';
import { DesktopMutationDirective } from '../../../shared/ui/narrow/desktop-mutation.directive';
import { DesktopRequiredNoticeComponent } from '../../../shared/ui/narrow/desktop-required-notice.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import {
  boundMessage,
  dismissedMessage,
  MAPPING_COPY,
  REFUSALS,
  stateLabel,
} from './case-mapping.copy';
import { CaseMappingStore, type ResolveOutcome } from './case-mapping.store';
import { CasePickerComponent } from './case-picker.component';

export interface MappingDecision {
  readonly title: string;
  readonly detail: string;
}

type Refused = Extract<ResolveOutcome, { ok: false }>;

@Component({
  selector: 'app-case-mapping-dialog',
  imports: [
    RouterLink,
    HlmDialogImports,
    HlmButton,
    AbsoluteTimeComponent,
    StatusPillComponent,
    RetryAfterComponent,
    InlineFeedbackComponent,
    DesktopMutationDirective,
    DesktopRequiredNoticeComponent,
    CopyableIdentifierComponent,
    CasePickerComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './case-mapping-dialog.component.html',
})
export class CaseMappingDialogComponent {
  protected readonly store = inject(CaseMappingStore);
  private readonly session = inject(SessionStore);
  private readonly viewport = inject(NarrowMutationPolicy);
  private readonly injector = inject(Injector);
  private destroyed = false;
  readonly row = input.required<CaseImportMappingDto>();
  readonly projectId = input.required<string>();
  /** The row left the list it was opened from, so it is no longer decidable here. */
  readonly stale = input(false);
  readonly closed = output<void>();
  readonly decided = output<MappingDecision>();

  protected readonly copy = MAPPING_COPY;
  protected readonly refusals = REFUSALS;
  protected readonly display = escapeFormatChars;
  protected readonly stateOf = stateLabel;
  protected readonly selected = signal<CaseDto | null>(null);
  protected readonly confirming = signal(false);
  protected readonly refused = signal<Refused | null>(null);
  protected readonly retryWait = createRetryAfterWait();
  private lastBody: ResolveCaseImportMappingRequest | null = null;

  private readonly canWrite = computed(() => this.session.has('case:write'));
  /** The server's refusal outranks the session's permission list, which can be out of date. */
  protected readonly permitted = computed(
    () => this.canWrite() && this.refused()?.refusal !== 'forbidden',
  );
  protected readonly decidable = computed(() => isDecidable(this.row()));
  protected readonly gone = computed(
    () => this.stale() || this.refused()?.refusal === 'mapping_gone',
  );
  protected readonly blocked = computed(
    () => !this.permitted() || this.store.submitting() || this.gone() || !this.retryWait.ready(),
  );
  protected readonly title = computed(() =>
    this.decidable() ? this.copy.reviewTitle : this.copy.viewTitle,
  );

  private readonly picker = viewChild(CasePickerComponent);
  private readonly refusalRegion = viewChild<ElementRef<HTMLElement>>('refusal');
  private readonly keepButton = viewChild<ElementRef<HTMLButtonElement>>('keepAsk');
  private readonly dismissButton = viewChild<ElementRef<HTMLButtonElement>>('dismissAsk');

  constructor() {
    inject(DestroyRef).onDestroy(() => (this.destroyed = true));
  }

  /** What explains a decision button: the refusal that disabled it, else the missing permission. */
  protected reasonId(disabled: boolean): string | null {
    // A button that only waits for a case selection must not be described by an unrelated refusal.
    const byRefusal = this.blocked() || this.refused()?.refusal === 'case_not_found';
    if (disabled && byRefusal && this.refused()) return 'mapping-refusal-reason';
    return this.permitted() ? null : 'mapping-no-write';
  }

  protected askDismiss(): void {
    this.confirming.set(true);
    this.focusAfterRender(() => this.keepButton());
  }

  protected keep(): void {
    // Keeping cannot recall a dismissal already on its way.
    if (this.store.submitting()) return;
    this.confirming.set(false);
    this.focusAfterRender(() => this.dismissButton());
  }

  protected requestClose(): void {
    if (!this.store.submitting()) this.closed.emit();
  }

  protected escape(event: Event): void {
    event.preventDefault();
    if (this.confirming() && !this.store.submitting()) this.keep();
    else this.requestClose();
  }

  protected bind(): void {
    const chosen = this.selected();
    if (chosen) void this.submit({ case_id: chosen.id });
  }

  protected dismiss(): void {
    void this.submit({ action: 'dismiss' });
  }

  protected retry(): void {
    if (this.lastBody) void this.submit(this.lastBody);
  }

  private async submit(body: ResolveCaseImportMappingRequest): Promise<void> {
    if (!this.viewport.allowsMutation() || this.blocked()) return;
    const identity = escapeFormatChars(this.row().name);
    const caseName = escapeFormatChars(this.selected()?.name ?? '');
    this.lastBody = body;
    this.refused.set(null);
    const outcome = await this.store.resolve(this.row().id, body);
    if (outcome === null || this.destroyed) return;
    if (outcome.ok) {
      this.decided.emit(
        body.case_id === undefined
          ? { title: this.copy.dismissedNotice, detail: dismissedMessage(identity) }
          : { title: this.copy.boundNotice, detail: boundMessage(identity, caseName) },
      );
      return;
    }
    this.confirming.set(false);
    this.refused.set(outcome);
    this.retryWait.start(outcome.error.retryAfterSeconds);
    // After a render the picker is enabled again, so it can preselect the suggestion.
    if (outcome.refusal === 'case_not_found') {
      afterNextRender(() => this.picker()?.reload(), { injector: this.injector });
    }
    this.focusAfterRender(() => this.refusalRegion());
  }

  private focusAfterRender(target: () => ElementRef<HTMLElement> | undefined): void {
    afterNextRender(
      () => {
        const element = target()?.nativeElement;
        element?.focus();
        // Focus alone can leave the target under the dialog's sticky header.
        element?.scrollIntoView({ block: 'center' });
      },
      { injector: this.injector },
    );
  }
}
