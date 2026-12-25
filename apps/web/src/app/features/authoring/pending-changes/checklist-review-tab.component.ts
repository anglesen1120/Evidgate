import { rowsDuringFetch } from '../../../shared/ui/data-table/rows-during-fetch';
import { FieldHintComponent } from '../../../shared/ui/forms/field-hint.component';
import { DOCUMENT } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  input,
  linkedSignal,
  resource,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard } from '@evidgate/ui/card';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { SessionStore } from '../../../core/session/session.store';
import { SectionHeaderComponent } from '../../../shared/ui/page-header/section-header.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { ForbiddenPatternComponent } from '../../../shared/ui/states/forbidden-pattern.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { DesktopMutationDirective } from '../../../shared/ui/narrow/desktop-mutation.directive';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { NumberValueComponent } from '../../../shared/ui/values/number-value.component';
import { DataTablePagerComponent } from '../../../shared/ui/data-table';
import { createFormFeedback } from '../../../shared/forms/form-feedback';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { FormErrorSummaryComponent } from '../../../shared/forms/form-error-summary.component';
import { codePoints } from '../editor/editor.model';
import { PENDING_COPY } from './pending-changes.copy';
import { queueRefusal } from './pending-changes.refusals';
import { PENDING_UI } from './pending-changes.ui-copy';
import { PendingChangeTableComponent } from './pending-change-table.component';
import { PendingChangesStore } from './pending-changes.store';
import { PendingConfirmComponent } from './pending-confirm.component';
import { MergeQueueDialogComponent, type PendingMerge } from './merge-queue-dialog.component';
import { SplitQueueDialogComponent } from './split-queue-dialog.component';
import type { PendingSplit } from './pending-changes.intent';

@Component({
  selector: 'app-checklist-review-tab',
  changeDetection: ChangeDetectionStrategy.OnPush,
  providers: [PendingChangesStore],
  imports: [
    FieldHintComponent,
    FormsModule,
    RouterLink,
    HlmButton,
    HlmCard,
    HlmInput,
    HlmLabel,
    SectionHeaderComponent,
    RequestStateComponent,
    ForbiddenPatternComponent,
    InlineFeedbackComponent,
    RetryAfterComponent,
    DesktopMutationDirective,
    PendingChangeTableComponent,
    CopyableIdentifierComponent,
    DataTablePagerComponent,
    NumberValueComponent,
    PendingConfirmComponent,
    MergeQueueDialogComponent,
    SplitQueueDialogComponent,
    FieldFeedbackComponent,
    FormErrorSummaryComponent,
  ],
  templateUrl: './checklist-review-tab.component.html',
  styleUrl: './checklist-review-tab.component.css',
  host: { '(focusin)': 'rememberFocus($event)' },
})
export class ChecklistReviewTabComponent {
  protected readonly store = inject(PendingChangesStore);
  protected readonly policy = inject(NarrowMutationPolicy);
  private readonly session = inject(SessionStore);
  private readonly document = inject(DOCUMENT);
  readonly projectId = input.required<string>();
  readonly itemId = input.required<string>();
  protected readonly copy = PENDING_COPY;
  protected readonly ui = PENDING_UI;
  private readonly scope = computed(() => ({ project: this.projectId(), item: this.itemId() }));
  protected readonly comment = linkedSignal({ source: this.scope, computation: () => '' });
  protected readonly reason = linkedSignal({ source: this.scope, computation: () => '' });
  protected readonly commentLimit = 2000;
  protected readonly reasonLimit = 500;
  protected readonly commentLength = computed(() => codePoints(this.comment(), this.commentLimit));
  protected readonly reasonLength = computed(() => codePoints(this.reason(), this.reasonLimit));
  private readonly commentTooLong = $localize`:@@authoring.pending-changes.comment-too-long:Use no more than 2,000 characters for the comment.`;
  private readonly reasonTooLong = $localize`:@@authoring.pending-changes.reason-too-long:Use no more than 500 characters for the reason.`;
  protected readonly queued = linkedSignal({ source: this.scope, computation: () => false });
  protected readonly consent = signal<{ project: string; item: string; reason: string } | null>(
    null,
  );
  protected readonly load = resource({
    params: () => (this.store.canRead() && this.itemId() ? this.scope() : undefined),
    loader: async ({ params }) => {
      await this.store.init(params.project, { targetId: params.item });
      return params;
    },
  });
  // The server scopes the read, but an ignored filter or an empty item id
  // must never render another checklist item's queued changes.
  protected readonly rows = computed(() => {
    const item = this.itemId();
    return item ? this.store.rows().filter((row) => row.target_id === item) : [];
  });
  protected readonly displayRows = rowsDuringFetch(
    () => (this.store.canRead() && !this.store.forbidden() ? this.scope() : null),
    this.store.queueLoading,
    this.rows,
  );
  protected readonly queueLink = computed(() => [...this.projectLink(), 'pending-changes']);
  protected readonly casesLink = computed(() => [...this.projectLink(), 'authoring', 'cases']);
  private readonly projectLink = computed(() => [
    '/orgs',
    this.session.currentProject()?.org_id ?? '',
    'projects',
    this.projectId(),
  ]);
  protected readonly cases = resource({
    params: () => (this.store.canRead() && this.itemId() ? this.scope() : undefined),
    loader: ({ params, abortSignal }) =>
      this.store.itemCases(params.project, params.item, abortSignal),
  });
  protected readonly liveCases = computed(() =>
    this.cases.hasValue()
      ? this.cases.value().items.filter((entry) => entry.state !== 'retired')
      : [],
  );
  // An empty item id never reads the queue (an empty scope would list every item).
  protected readonly status = computed<'loading' | 'ready' | 'error'>(() =>
    !this.itemId() || this.store.queueStatus() === 'ready'
      ? 'ready'
      : this.store.queueStatus() === 'error'
        ? 'error'
        : 'loading',
  );
  private readonly rejectedReason = linkedSignal({
    source: this.scope,
    computation: (): string | null => null,
  });
  protected readonly reasonRefused = computed(
    () =>
      this.reason() === this.rejectedReason() &&
      this.store.enqueueError()?.kind === 'validation' &&
      this.store.enqueueError()?.details.some((detail) => detail.path === '/reason'),
  );
  protected readonly feedback = linkedSignal({
    source: this.scope,
    computation: () =>
      createFormFeedback([
        {
          id: 'review-comment',
          label: this.copy.commentLabel,
          hint: this.ui.commentHint,
          describedBy: 'review-comment-count',
          error: () =>
            this.retryKind() === 'delete'
              ? null
              : this.commentLength() > this.commentLimit
                ? this.commentTooLong
                : this.comment().trim()
                  ? null
                  : this.ui.commentRequired,
        },
        {
          id: 'review-reason',
          label: this.ui.queueReason,
          describedBy: 'review-reason-count',
          error: () =>
            this.reasonLength() > this.reasonLimit
              ? this.reasonTooLong
              : this.reasonRefused()
                ? this.ui.reasonRejected
                : null,
        },
      ]),
  });
  protected readonly retryKind = signal<'comment' | 'delete'>('comment');
  protected readonly refusal = computed(() => {
    const error = this.store.enqueueError();
    return error ? queueRefusal(error) : null;
  });
  protected readonly deniedWrite = computed(() => this.store.enqueueError()?.kind === 'forbidden');
  protected readonly blocked = computed(
    () =>
      !this.store.canWrite() ||
      this.store.queueing() ||
      !this.store.retryReady() ||
      this.deniedWrite(),
  );
  protected readonly retryFailure = computed(() => {
    const error = this.store.enqueueError();
    return error?.kind === 'rate_limited' || error?.kind === 'unavailable' ? error : null;
  });
  /** The open merge or split dialog; `structuralDone` closes it once the change is queued. */
  protected readonly structural = linkedSignal({
    source: this.scope,
    computation: (): 'merge' | 'split' | null => null,
  });
  protected readonly structuralDone = linkedSignal({
    source: this.structural,
    computation: () => false,
  });
  /** The tab's own reason as it stood when a merge or split dialog opened over it. */
  private readonly formReason = linkedSignal({ source: this.scope, computation: () => '' });
  private readonly inspection = viewChild<ElementRef<HTMLElement>>('inspection');
  private focused: HTMLElement | null = null;
  constructor() {
    afterRenderEffect(() => {
      if (!this.policy.canMutate()) {
        if (this.consent()) this.consent.set(null);
        if (this.structural()) this.structural.set(null);
        if (
          this.focused &&
          !this.focused.isConnected &&
          this.document.activeElement === this.document.body
        )
          this.inspection()?.nativeElement.focus();
      }
    });
  }
  protected rememberFocus(event: FocusEvent): void {
    this.focused = event.target instanceof HTMLElement ? event.target : null;
  }
  protected async queueComment(): Promise<void> {
    this.queued.set(false);
    this.retryKind.set('comment');
    if (!this.policy.allowsMutation() || this.blocked() || !this.feedback().submit()) return;
    const scope = this.scope();
    const reason = this.reason();
    const saved = await this.store.queueComment(scope.item, this.comment(), reason || undefined);
    if (scope !== this.scope()) return;
    this.rejectedReason.set(reason);
    if (saved) {
      this.comment.set('');
      this.queued.set(true);
      this.feedback().reset();
    } else if (this.reasonRefused()) this.feedback().submit();
  }
  protected openStructural(kind: 'merge' | 'split'): void {
    if (!this.policy.allowsMutation() || this.blocked()) return;
    this.store.clearEnqueueError();
    this.queued.set(false);
    this.formReason.set(this.reason());
    this.structural.set(kind);
  }
  /** Also fires when a queued change closes the dialog; only an abandoned one drops its edits. */
  protected dismissStructural(): void {
    if (!this.structuralDone()) this.reason.set(this.formReason());
    this.structural.set(null);
  }
  protected async queueMerge({ survivorId, sourceIds }: PendingMerge): Promise<void> {
    await this.queueStructural((reason) => this.store.queueMerge(survivorId, sourceIds, reason));
  }
  protected async queueSplit(split: PendingSplit): Promise<void> {
    const item = this.itemId();
    await this.queueStructural((reason) => this.store.queueSplit(item, split, reason));
  }
  private async queueStructural(
    send: (reason: string | undefined) => Promise<boolean>,
  ): Promise<void> {
    if (!this.policy.allowsMutation() || this.blocked()) return;
    const scope = this.scope();
    const saved = await send(this.reason() || undefined);
    if (scope !== this.scope() || !saved) return;
    this.structuralDone.set(true);
    this.queued.set(true);
  }
  protected openDelete(): void {
    if (!this.policy.allowsMutation() || this.blocked()) return;
    this.retryKind.set('delete');
    if (!this.feedback().submit()) return;
    this.consent.set({ ...this.scope(), reason: this.reason() });
  }
  protected async confirmDelete(): Promise<void> {
    const consent = this.consent();
    this.consent.set(null);
    if (
      !consent ||
      !this.policy.allowsMutation() ||
      this.blocked() ||
      consent.project !== this.projectId() ||
      consent.item !== this.itemId()
    )
      return;
    this.queued.set(false);
    this.retryKind.set('delete');
    const saved = await this.store.queueDelete(consent.item, consent.reason || undefined);
    if (consent.project !== this.projectId() || consent.item !== this.itemId()) return;
    this.rejectedReason.set(consent.reason);
    if (saved) {
      this.queued.set(true);
      this.feedback().reset();
    } else if (this.reasonRefused()) this.feedback().submit();
  }
}
