import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  Injector,
  LOCALE_ID,
  viewChild,
} from '@angular/core';
import { HlmButton } from '@evidgate/ui/button';

import { RetryAfterComponent } from '../../../shared/ui/conflict/retry-after.component';
import { InlineFeedbackComponent } from '../../../shared/ui/states/inline-feedback.component';
import { blockingText, type GenerationLocale } from './generation-messages';
import { GenerationReviewStore } from './generation-review.store';
import { GenerationRunStore } from './generation-run.store';

/**
 * Accepts exactly the chosen ready drafts of the current run and reports what the server took.
 * A stale version accepts nothing: the selection stays and only an explicit reload moves on.
 */
@Component({
  selector: 'app-generation-accept-bar',
  imports: [HlmButton, InlineFeedbackComponent, RetryAfterComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
  templateUrl: './generation-accept-bar.component.html',
})
export class GenerationAcceptBarComponent {
  private readonly run = inject(GenerationRunStore);
  private readonly injector = inject(Injector);
  private readonly locale: GenerationLocale = inject(LOCALE_ID).startsWith('vi') ? 'vi' : 'en';
  protected readonly review = inject(GenerationReviewStore);
  private readonly outcome = viewChild.required<ElementRef<HTMLElement>>('outcome');
  private readonly reloadLabel = $localize`:@@authoring.generation.reload:Reload`;

  protected readonly readyCount = computed(() => this.review.readyDrafts().length);
  protected readonly selectedCount = computed(() => this.review.acceptRefs().length);
  protected readonly refusalText = computed(() => {
    const refusal = this.review.refusal();
    return refusal ? blockingText(refusal.kind, this.locale) : null;
  });
  /** These refusals mean the drafts on screen are out of date. */
  protected readonly refusalAction = computed(() => {
    const kind = this.review.refusal()?.kind;
    return kind === 'not_a_draft' || kind === 'not_in_generation' ? this.reloadLabel : undefined;
  });
  /** A failure the server did not settle: the same request may be sent again. */
  protected readonly unsettled = computed(() => {
    const error = this.review.acceptError();
    return error?.retryable && !this.review.stale() ? error : null;
  });
  protected readonly cooldown = computed(() => {
    const error = this.unsettled();
    return error?.kind === 'rate_limited' ||
      (error?.kind === 'unavailable' && error.retryAfterSeconds !== null)
      ? error
      : null;
  });
  /** What the server took, named from the drafts; a partial take states both numbers. */
  protected readonly accepted = computed(() => {
    const accepted = this.review.accepted();
    if (accepted === null) return null;
    const drafts = this.review.drafts();
    const count = accepted.length;
    const requested = this.review.acceptedRequestCount();
    const title = this.review.partial()
      ? $localize`:@@authoring.generation.partial-title:Only ${count}:count: of ${requested}:requested: chosen drafts were accepted`
      : $localize`:@@authoring.generation.accepted-title:Accepted drafts: ${count}:count:`;
    const names = accepted.map((ref) => ({
      id: `${ref.entity_kind}:${ref.entity_id}`,
      name:
        drafts.find(
          (draft) => draft.entityKind === ref.entity_kind && draft.entityId === ref.entity_id,
        )?.title ?? ref.entity_id,
      version: `v${ref.version_no}`,
    }));
    return { title, names };
  });

  protected async accept(): Promise<void> {
    const accepted = await this.review.accept();
    if (accepted !== null) void this.run.refresh();
    // The pressed button disables with the outcome; keep the place on the result instead of body.
    afterNextRender(() => this.outcome().nativeElement.focus(), { injector: this.injector });
  }

  protected async reload(): Promise<void> {
    await this.review.reload();
    await this.run.refresh();
  }
}
