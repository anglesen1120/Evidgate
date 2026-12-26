import {
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  input,
  viewChild,
  viewChildren,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardContent, HlmCardHeader } from '@evidgate/ui/card';

import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { SectionHeaderComponent } from '../../../shared/ui/page-header';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import type { ManualInputView, ReleaseView } from '../data/release-model';
import { ReleaseReturnFocusDirective } from '../data/release-return-focus.directive';
import { RELEASE_COPY } from './release-view-copy';
import {
  componentReasons,
  componentStatus,
  EVIDENCE_STATE_WORDS,
  freshnessSentence,
  needsContext,
  reasonText,
  runQuery,
  shortId,
  staleState,
  type DecisionAvailability,
} from './release-view-facts';

const MANUAL_STATUS: Readonly<Record<ManualInputView['status'], string>> = {
  counted: RELEASE_COPY.manualCounted,
  superseded: RELEASE_COPY.manualSuperseded,
  mismatch: RELEASE_COPY.manualMismatch,
};

@Component({
  selector: 'app-release-evidence-context',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterLink,
    HlmButton,
    HlmCard,
    HlmCardContent,
    HlmCardHeader,
    AbsoluteTimeComponent,
    SectionHeaderComponent,
    CopyableIdentifierComponent,
    ReleaseReturnFocusDirective,
  ],
  host: {
    class: 'grid min-w-0 items-start gap-4 wrap-anywhere',
    '[class.xl:grid-cols-[minmax(0,5fr)_minmax(0,2fr)]]': 'stored() !== null',
  },
  templateUrl: './release-evidence-context.component.html',
})
export class ReleaseEvidenceContextComponent {
  readonly view = input.required<ReleaseView>();
  readonly availability = input.required<DecisionAvailability>();

  protected readonly copy = RELEASE_COPY;
  protected readonly escape = escapeFormatChars;
  protected readonly shortId = shortId;
  protected readonly runQuery = runQuery;
  protected readonly status = componentStatus;
  protected readonly reasons = componentReasons;
  protected readonly stale = staleState;
  protected readonly sentence = freshnessSentence;
  protected readonly stateWords = EVIDENCE_STATE_WORDS;
  protected readonly reasonText = reasonText;
  protected readonly manualStatus = MANUAL_STATUS;
  protected readonly entries = computed(() => this.view().components.filter(needsContext));
  /** One hash when every used evaluation shares it, otherwise each component's own. */
  protected readonly policyHashes = computed(() => {
    const rows = this.view().components.flatMap(({ componentKey, evaluation }) =>
      evaluation?.policyHash ? [{ componentKey, hash: evaluation.policyHash }] : [],
    );
    const first = rows[0]?.hash ?? null;
    return { rows, shared: rows.every((row) => row.hash === first) ? first : null };
  });
  /** The decision, only when one is stored: the pinned policy panel has nothing to say otherwise. */
  protected readonly stored = computed(() => {
    const decision = this.view().decision;
    return decision?.aggregate.kind === 'stored' ? decision : null;
  });
  protected readonly emptyText = computed(() => {
    if (this.availability() === 'hidden') return this.copy.contextHidden;
    if (this.availability() === 'unavailable') return this.copy.contextUnavailable;
    if (this.availability() === 'loading') return this.copy.loadingShort;
    return this.stored() === null ? this.copy.contextPending : this.copy.contextClear;
  });

  private readonly context = viewChild.required<ElementRef<HTMLElement>>('context');
  private readonly facts = viewChildren<ElementRef<HTMLElement>>('fact');

  /** Focuses the component's entry, or the whole context when it has none. */
  focus(componentKey?: string): void {
    const target = this.facts().find(
      (fact) => fact.nativeElement.dataset['component'] === componentKey,
    );
    (target ?? this.context()).nativeElement.focus();
  }
}
