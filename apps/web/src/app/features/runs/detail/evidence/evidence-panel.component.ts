import { DOCUMENT, Location } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, input, output } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { Router } from '@angular/router';
import type { EvidenceRevision } from '@evidgate/sdk';
import { HlmAlertImports } from '@evidgate/ui/alert';
import { HlmBadge } from '@evidgate/ui/badge';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCardImports } from '@evidgate/ui/card';
import { map, startWith } from 'rxjs';
import type { ApiError } from '../../../../core/http/api-error';
import { AbsoluteTimeComponent } from '../../../../shared/time/absolute-time.component';
import {
  MissingReasonList,
  type MissingReason,
} from '../../../../shared/ui/annotations/missing-reason-list.component';
import { RetryAfterComponent } from '../../../../shared/ui/conflict';
import { ErrorPatternComponent } from '../../../../shared/ui/states/error-pattern.component';
import { ForbiddenPatternComponent } from '../../../../shared/ui/states/forbidden-pattern.component';
import { NotFoundPatternComponent } from '../../../../shared/ui/states/not-found-pattern.component';
import { patternForError } from '../../../../shared/ui/states/state-pattern';
import { LoadingPatternComponent } from '../../../../shared/ui/states/loading-pattern.component';
import { CopyValueButtonComponent } from '../../../../shared/ui/values/copy-value-button.component';
import { NumberValueComponent } from '../../../../shared/ui/values/number-value.component';
import { ShellIconComponent } from '../../../../shell/layout/shell-icon.component';
import type { DecisionViewModel } from '../../../../shared/run/decision-view-model';
import type { RevisionsStatus } from '../revision-walk';
import { EvidenceRevisionSelectorComponent } from './evidence-revision-selector.component';
import { missingReasonEntries, type ConfirmedMissingTarget } from './missing-reasons';
import { resolveEvidenceAnchor } from '../../../../shared/run/run-evidence-anchors';

/** Revision reads and refusals remain visible even when the independent decision read fails. */
@Component({
  selector: 'app-evidence-panel',
  imports: [
    HlmAlertImports,
    HlmBadge,
    HlmButton,
    HlmCardImports,
    EvidenceRevisionSelectorComponent,
    LoadingPatternComponent,
    ErrorPatternComponent,
    ForbiddenPatternComponent,
    NotFoundPatternComponent,
    RetryAfterComponent,
    MissingReasonList,
    CopyValueButtonComponent,
    AbsoluteTimeComponent,
    NumberValueComponent,
    ShellIconComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0', '(click)': 'onLinkClick($event)' },
  templateUrl: './evidence-panel.component.html',
})
export class EvidencePanelComponent {
  private readonly document = inject(DOCUMENT);

  private readonly router = inject(Router);

  private readonly location = inject(Location);

  protected readonly sectionSize = 'section' as const;
  protected readonly subsectionSize = 'subsection' as const;
  /** `null` while the decision read has not answered: the panel shows its own revision state. */
  readonly decision = input<DecisionViewModel | null>(null);
  /** The revision the URL/view is pinned to; `null` until a pin is chosen. */
  readonly pinnedRevision = input<number | null>(null);
  /** The loaded list row for that pin, or `null` while it is not on a loaded page. */
  readonly pinned = input<EvidenceRevision | null>(null);
  readonly revisions = input<readonly EvidenceRevision[] | null>(null);
  readonly revisionsStatus = input<RevisionsStatus>('idle');
  readonly revisionsError = input<ApiError | null>(null);
  readonly revisionsHasMore = input(false);
  readonly revisionsLoadingMore = input(false);
  /** A known revision above the pin: the banner offers the newest one, never an automatic jump. */
  readonly newerRevisionExists = input(false);
  readonly latestRevisionNo = input<number | null>(null);
  readonly retryEligible = input(false);
  /**
   * Relations the caller confirmed from run data for the *current* collection. A historical pin is
   * not that collection, so its literals get no target links.
   */
  readonly confirmedTargets = input<readonly ConfirmedMissingTarget[]>([]);
  readonly selectRevision = output<number>();
  readonly loadOlder = output<void>();
  readonly viewLatest = output<void>();
  readonly retry = output<void>();

  /**
   * The current route URL, qualified with the app's base href. A reason link's `href` is built
   * from it, because a bare `#…` resolves against the base and would navigate to the site root;
   * a localized build serves `/vi/`, and `Router.url` alone drops that prefix.
   */
  private readonly currentUrl = toSignal(
    this.router.events.pipe(
      startWith(null),
      map(() => this.location.prepareExternalUrl(this.router.url)),
    ),
    { initialValue: this.location.prepareExternalUrl(this.router.url) },
  );

  protected readonly copy = {
    title: $localize`:@@runs.evidence.title:Evidence`,
    loading: $localize`:@@runs.evidence.loading:Loading evidence revisions`,
    emptyTitle: $localize`:@@runs.evidence.empty-title:No frozen evidence revision yet`,
    emptyDescription: $localize`:@@runs.evidence.empty-description:Collection may still be in progress. No evidence verdict is inferred.`,
    searchOlder: $localize`:@@runs.evidence.search-older:This revision is not in the loaded pages. Load older revisions to look for it.`,
    selectedUnavailable: $localize`:@@runs.evidence.selected-unavailable:Selected revision unavailable`,
    newerTitle: $localize`:@@runs.evidence.newer-title:A newer revision exists`,
    viewLatest: $localize`:@@runs.evidence.view-latest:View latest revision`,
    missingTitle: $localize`:@@runs.evidence.missing-title:Missing evidence reasons`,
    sections: $localize`:@@runs.evidence.sections:Evidence sections`,
    producersTitle: $localize`:@@runs.detail.producers.title:Producers`,
    missingUnavailable: $localize`:@@runs.evidence.missing-unavailable:Missing evidence reasons unavailable`,
    evaluationReference: $localize`:@@runs.evidence.evaluation-reference:Live evaluation reference`,
    noEvaluation: $localize`:@@runs.evidence.no-evaluation:No live evaluation recorded for this revision`,
    historicalDetails: $localize`:@@runs.evidence.historical-details:Historical decision details are not available from this reference.`,
  };

  /**
   * True only while the pin is the revision the live decision was evaluated at: the decision body
   * is then the authoritative data for this view, and no list row is needed for it.
   */
  protected readonly decisionBound = computed(() => {
    const decision = this.decision();
    const pinned = this.pinnedRevision();
    return (
      decision?.kind === 'evaluated' && (pinned === null || pinned === decision.evidenceRevision)
    );
  });

  /** The pin names an older revision than the live decision's: decision data must not be reused. */
  protected readonly historical = computed(() => {
    const decision = this.decision();
    const pinned = this.pinnedRevision();
    return (
      decision?.kind === 'evaluated' && pinned !== null && pinned !== decision.evidenceRevision
    );
  });

  /**
   * The literals only when an explicit array exists. The list is authoritative for a historical
   * pin, and `[]` is legitimate only for a complete revision: an incomplete row without reasons is
   * a contract inconsistency, not "nothing missing", so it stays unavailable.
   */
  protected readonly missing = computed<readonly string[] | null>(() => {
    if (this.decisionBound()) {
      const decision = this.decision();
      return decision?.kind === 'evaluated' && Array.isArray(decision.missing)
        ? decision.missing
        : null;
    }
    const pinned = this.pinned();
    if (pinned === null) return null;
    return pinned.completeness === 'complete' || pinned.missing.length > 0 ? pinned.missing : null;
  });

  /** The missing-reason section is rendered unless the revision is complete with no reason. */
  protected readonly showMissing = computed(() => {
    const codes = this.missing();
    return codes === null || codes.length > 0;
  });

  /** An in-page section of this view, qualified like a reason link so the base href cannot win. */
  protected sectionHref(id: string): string {
    return `${this.currentUrl().split('#')[0] ?? ''}#${id}`;
  }

  /**
   * The reason entries, with every target link qualified by the current route path and query. The
   * shared list renders `href` verbatim, so the fragment is completed here: it stays copyable and
   * openable in a new tab, and a plain click is handled in this panel instead.
   */
  protected readonly reasons = computed<readonly MissingReason[]>(() => {
    const base = this.currentUrl().split('#')[0] ?? '';
    const entries = missingReasonEntries(
      this.missing() ?? [],
      this.historical() ? [] : this.confirmedTargets(),
    );
    return entries.map((reason) =>
      reason.href?.startsWith('#') ? { ...reason, href: `${base}${reason.href}` } : reason,
    );
  });

  /** A successful empty page: nothing frozen yet, and no pin to look for. */
  protected readonly noFrozenRevision = computed(
    () =>
      this.revisionsStatus() === 'ready' &&
      (this.revisions()?.length ?? 0) === 0 &&
      this.pinnedRevision() === null &&
      !this.decisionBound(),
  );

  protected readonly showSelector = computed(
    () => this.revisionsStatus() === 'ready' && (this.revisions()?.length ?? 0) > 0,
  );

  /** A read is in flight: the first page, or an older page over rows already on screen. */
  protected readonly busy = computed(
    () => this.revisionsStatus() === 'loading' || this.revisionsLoadingMore(),
  );

  /** A follow-up page failed over rows that stay readable: its own notice, never the region's. */
  protected readonly continuationFailure = computed(
    () => this.revisionsStatus() === 'ready' && this.revisionsError() !== null,
  );

  /** A refused first read gets the fixed panel for its kind; anything else is a failure to show. */
  protected readonly firstLoadRefusal = computed(() =>
    this.revisionsStatus() === 'error' ? patternForError(this.revisionsError()) : null,
  );

  /** The failure's own wait window, as the decision region presents it. */
  protected readonly retryAfter = computed(() => {
    const failure = this.revisionsError();
    return failure?.kind === 'rate_limited' ||
      (failure?.kind === 'unavailable' && failure.retryAfterSeconds !== null)
      ? failure
      : null;
  });

  /** The pin is not on a loaded page: more pages mean "look older", none means unavailable. */
  private readonly pinNotLoaded = computed(
    () => this.pinnedRevision() !== null && this.pinned() === null,
  );

  protected readonly searchOlder = computed(() => this.pinNotLoaded() && this.revisionsHasMore());

  protected readonly pinUnavailable = computed(
    () => this.pinNotLoaded() && !this.revisionsHasMore() && this.revisionsStatus() === 'ready',
  );

  protected selectedLabel(revision: number): string {
    return $localize`:@@runs.evidence.selected-revision:Selected evidence revision: ${revision}:revision:`;
  }

  protected newerDescription(): string {
    const selected = this.pinnedRevision();
    const latest = this.latestRevisionNo();
    if (selected === null || latest === null) return '';
    return $localize`:@@runs.evidence.newer-description:You are viewing revision ${selected}:selected:. The newest revision is ${latest}:latest:.`;
  }

  /**
   * A reason or section link is an in-page target, so a plain activation scrolls and focuses it
   * instead of navigating. Modified activations keep the browser's own behaviour: the qualified
   * `href` opens the same view with the fragment in a new tab.
   */
  protected onLinkClick(event: MouseEvent): void {
    if (event.defaultPrevented || event.button !== 0) return;
    if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    const target = event.target;
    const anchor =
      target instanceof Element ? target.closest('a.reason-link, a[data-section-link]') : null;
    if (!(anchor instanceof HTMLAnchorElement)) return;
    const href = anchor.getAttribute('href') ?? '';
    const fragment = href.slice(href.indexOf('#'));
    if (!fragment.startsWith('#')) return;
    const section = anchor.getAttribute('data-section-link');
    const row =
      section === null
        ? resolveEvidenceAnchor(fragment, this.document)
        : this.document.getElementById(section);
    // An inactive or paginated panel can only mount its target after fragment navigation.
    if (row === null) return;
    event.preventDefault();
    row.scrollIntoView?.({ block: 'start', inline: 'nearest' });
    row.focus({ preventScroll: true });
  }
}
