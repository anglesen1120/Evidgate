import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  computed,
  inject,
  linkedSignal,
  output,
  signal,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import type { RequirementDetailDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmIcon } from '@evidgate/ui/icon';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';

import { RequirementsDataService } from '../../../core/data/requirements-data.service';
import type { ApiError } from '../../../core/http/api-error';
import { FieldHintComponent } from '../../../shared/ui/forms/field-hint.component';
import { DesktopRequiredNoticeComponent, NarrowMutationPolicy } from '../../../shared/ui/narrow';
import { AuthoringDataService } from '../authoring-data.service';
import {
  loadCandidates,
  type CandidateRow,
  type LinkTargetKind,
} from './requirement-link-candidates';
import { REQUIREMENT_LINK_DIALOG_COPY } from './requirement-link-dialog.copy';
import { RequirementCoverageStore } from './requirement-coverage.store';
import { RequirementEditorStore } from './requirement-editor.store';
import { RequirementsRoute } from './requirements-route';

interface PinnedHead {
  readonly id: string;
  readonly no: number;
}

/**
 * Picks one checklist item or manual case to pin to the requirement head the user has seen. The
 * selection is never authority: the server re-checks scope. A head that moved is never adopted
 * without the user reading it first.
 */
@Component({
  selector: 'app-requirement-link-dialog',
  imports: [
    FormsModule,
    HlmButton,
    HlmDialogImports,
    HlmIcon,
    HlmInput,
    HlmLabel,
    DesktopRequiredNoticeComponent,
    FieldHintComponent,
  ],
  templateUrl: './requirement-link-dialog.component.html',
  styleUrl: './requirement-link-dialog.component.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequirementLinkDialogComponent {
  private readonly coverage = inject(RequirementCoverageStore);
  private readonly editor = inject(RequirementEditorStore);
  private readonly authoring = inject(AuthoringDataService);
  private readonly data = inject(RequirementsDataService);
  private readonly route = inject(RequirementsRoute);
  private readonly policy = inject(NarrowMutationPolicy);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  readonly done = output<void>();

  protected readonly copy = REQUIREMENT_LINK_DIALOG_COPY;
  protected readonly kinds: readonly { value: LinkTargetKind; label: string }[] = [
    { value: 'item', label: this.copy.kindItem },
    { value: 'case', label: this.copy.kindCase },
  ];
  protected readonly kind = signal<LinkTargetKind>('item');
  protected readonly term = signal('');
  protected readonly rows = signal<readonly CandidateRow[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly listStatus = signal<'loading' | 'ready' | 'error'>('loading');
  protected readonly moreStatus = signal<'idle' | 'loading' | 'error'>('idle');
  /** The row itself, so the choice survives a search or a reload that no longer lists it. */
  protected readonly selected = signal<CandidateRow | null>(null);
  protected readonly alreadyLinked = signal(false);
  protected readonly reviewStatus = signal<'idle' | 'loading' | 'error'>('idle');
  protected readonly reviewedHead = signal<RequirementDetailDto | null>(null);

  /**
   * The head whose content the editor loaded, not the coverage one: coverage refreshes itself after
   * a refusal, so a reopened dialog would otherwise pin a version nobody has read. The refusal
   * itself is remembered by the coverage store, because the editor reloads to the new head.
   */
  private readonly pinned = linkedSignal<RequirementDetailDto | undefined, PinnedHead | null>({
    source: () => this.editor.base()?.view,
    computation: (view, previous) =>
      previous?.value ?? (view ? { id: view.head_version_id, no: view.head_version_no } : null),
  });
  protected readonly pinnedNo = computed(() => this.pinned()?.no ?? null);
  // A reopened dialog pins the reloaded head, so the refused number comes from the refusal.
  protected readonly seenNo = computed(() =>
    this.coverage.reviewRequired() ? this.coverage.refusedVersionNo() : this.pinnedNo(),
  );
  protected readonly busy = computed(() => this.coverage.linkBusy());
  private readonly failure = computed<ApiError | null>(() => this.coverage.linkFailure());
  protected readonly needsReview = computed(() => {
    if (this.coverage.reviewRequired() || this.failure()?.kind === 'precondition_failed')
      return true;
    const seen = this.pinnedNo();
    return seen !== null && (this.coverage.view()?.head_version_no ?? seen) > seen;
  });
  protected readonly failureText = computed(() => {
    const kind = this.failure()?.kind;
    if (!kind || kind === 'precondition_failed') return null;
    return kind === 'conflict' ? this.copy.failureStale : this.copy.failureGeneric;
  });
  protected readonly blocked = computed<'permission' | 'desktop' | 'unavailable' | null>(() => {
    if (!this.route.canWrite()) return 'permission';
    if (!this.policy.canMutate()) return 'desktop';
    return this.coverage.canLink() || this.busy() ? null : 'unavailable';
  });
  protected readonly canConfirm = computed(
    () =>
      this.selected() !== null &&
      this.pinned() !== null &&
      !this.needsReview() &&
      !this.busy() &&
      this.blocked() === null,
  );

  private controller: AbortController | null = null;
  private reviewController: AbortController | null = null;
  private searchTimer = 0;

  constructor() {
    this.destroyRef.onDestroy(() => {
      this.controller?.abort();
      this.reviewController?.abort();
      clearTimeout(this.searchTimer);
    });
    // A refusal left by an earlier dialog says nothing about the head shown to this one.
    this.coverage.dismissLinkFailure();
    void this.reload();
  }

  protected setKind(kind: LinkTargetKind): void {
    if (this.kind() === kind) return;
    this.kind.set(kind);
    this.selected.set(null);
    this.alreadyLinked.set(false);
    void this.reload();
  }

  protected onTermChange(term: string): void {
    this.term.set(term);
    clearTimeout(this.searchTimer);
    this.searchTimer = window.setTimeout(() => void this.reload(), 250);
  }

  protected select(row: CandidateRow): void {
    this.selected.set(row);
    this.alreadyLinked.set(false);
  }

  protected async reload(): Promise<void> {
    this.rows.set([]);
    this.nextCursor.set(null);
    this.moreStatus.set('idle');
    this.listStatus.set('loading');
    const signal = this.restart();
    try {
      const page = await loadCandidates(this.authoring, this.query(null), signal);
      if (signal.aborted) return;
      this.rows.set(page.rows);
      this.nextCursor.set(page.next);
      this.listStatus.set('ready');
    } catch {
      if (!signal.aborted) this.listStatus.set('error');
    }
  }

  protected async loadMore(button: HTMLElement): Promise<void> {
    const cursor = this.nextCursor();
    if (!cursor || this.moreStatus() === 'loading') return;
    this.moreStatus.set('loading');
    const signal = this.restart();
    try {
      const page = await loadCandidates(this.authoring, this.query(cursor), signal);
      if (signal.aborted) return;
      const first = this.rows().length;
      // The control leaves with the last page; keyboard users continue at the first new target.
      const handOver = page.next === null && button.ownerDocument.activeElement === button;
      this.rows.update((current) => [...current, ...page.rows]);
      this.nextCursor.set(page.next);
      this.moreStatus.set('idle');
      if (handOver) {
        // A filtered last page can add nothing; the search field is then the nearest control.
        this.focusAfterRender(`[data-link-candidate="${first}"]`, 'input');
      }
    } catch {
      if (!signal.aborted) this.moreStatus.set('error');
    }
  }

  protected async reviewCurrent(): Promise<void> {
    const scope = this.route.scope();
    const id = this.route.requirementId();
    if (!scope || !id || this.reviewStatus() === 'loading') return;
    this.reviewStatus.set('loading');
    this.reviewController = new AbortController();
    const { signal } = this.reviewController;
    try {
      const { view } = await this.data.getRequirement(scope.projectId, id, signal);
      if (signal.aborted) return;
      this.reviewedHead.set(view);
      this.pinned.set({ id: view.head_version_id, no: view.head_version_no });
      this.coverage.dismissLinkFailure();
      this.coverage.markReviewed();
      this.reviewStatus.set('idle');
      this.focusAfterRender('[data-link-review-heading]');
    } catch {
      if (!signal.aborted) this.reviewStatus.set('error');
    }
  }

  protected async confirm(): Promise<void> {
    const chosen = this.selected();
    const head = this.pinned();
    if (!chosen || !head || !this.canConfirm() || !this.policy.allowsMutation()) return;
    const target =
      this.kind() === 'item' ? { checklistItemId: chosen.id } : { manualTestCaseId: chosen.id };
    const linked = await this.coverage.link(target, head.id, head.no);
    if (!linked) return;
    if (this.coverage.linkChanged() === false) {
      this.alreadyLinked.set(true);
      return;
    }
    this.done.emit();
  }

  private restart(): AbortSignal {
    this.controller?.abort();
    this.controller = new AbortController();
    return this.controller.signal;
  }

  private query(cursor: string | null) {
    return {
      projectId: this.route.scope()?.projectId ?? '',
      kind: this.kind(),
      term: this.term().trim(),
      cursor,
    };
  }

  private focusAfterRender(selector: string, fallback?: string): void {
    const find = (query: string) => this.host.nativeElement.querySelector<HTMLElement>(query);
    afterNextRender(() => (find(selector) ?? (fallback ? find(fallback) : null))?.focus(), {
      injector: this.injector,
    });
  }
}
