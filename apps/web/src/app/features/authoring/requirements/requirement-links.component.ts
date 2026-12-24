import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  TemplateRef,
  computed,
  inject,
  input,
  linkedSignal,
  signal,
  viewChild,
} from '@angular/core';
import type { RequirementCoverageCaseDto, RequirementCoverageTargetDto } from '@evidgate/sdk';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCheckbox } from '@evidgate/ui/checkbox';
import { HlmDialogImports } from '@evidgate/ui/dialog';
import { HlmIcon } from '@evidgate/ui/icon';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { DataTableComponent } from '../../../shared/ui/data-table/data-table.component';
import type {
  DataTableCellContext,
  DataTableColumn,
} from '../../../shared/ui/data-table/data-table-column';
import { RowActionComponent } from '../../../shared/ui/data-table/row-action.component';
import {
  StatusPillComponent,
  type StatusTone,
} from '../../../shared/ui/chips/status-pill.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { REQUIREMENT_COVERAGE_COPY } from './requirement-coverage.copy';
import { REQUIREMENT_LINKS_COPY } from './requirement-links.copy';
import { RequirementCoverageStore } from './requirement-coverage.store';
import { RequirementEditorStore } from './requirement-editor.store';
import { RequirementLinkDialogComponent } from './requirement-link-dialog.component';
import {
  RequirementLinkReviewDialogComponent,
  type LinkReviewMode,
} from './requirement-link-review-dialog.component';
import { linkState } from './requirement-link-state';
import { RequirementTargetDialogComponent } from './requirement-target-dialog.component';

type TargetCell = TemplateRef<DataTableCellContext<RequirementCoverageTargetDto>>;
type CaseCell = TemplateRef<DataTableCellContext<RequirementCoverageCaseDto>>;

const COPY = REQUIREMENT_LINKS_COPY;

type CaseResultKey =
  NonNullable<RequirementCoverageCaseDto['latest_result']>['status'] | 'not_executed';

/** The same words as the Coverage counts, so a row and a count name one result alike. */
const CASE_RESULTS: Record<CaseResultKey, { readonly tone: StatusTone; readonly label: string }> = {
  passed: { tone: 'success', label: REQUIREMENT_COVERAGE_COPY.passed },
  failed: { tone: 'danger', label: REQUIREMENT_COVERAGE_COPY.failed },
  blocked: { tone: 'warning', label: REQUIREMENT_COVERAGE_COPY.blocked },
  skipped: { tone: 'neutral', label: REQUIREMENT_COVERAGE_COPY.skipped },
  not_executed: { tone: 'neutral', label: REQUIREMENT_COVERAGE_COPY.notExecuted },
};

@Component({
  selector: 'app-requirement-links',
  imports: [
    AbsoluteTimeComponent,
    CopyableIdentifierComponent,
    DataTableComponent,
    HlmButton,
    HlmCheckbox,
    HlmDialogImports,
    HlmIcon,
    RequestStateComponent,
    RowActionComponent,
    StatusPillComponent,
    RequirementLinkDialogComponent,
    RequirementLinkReviewDialogComponent,
    RequirementTargetDialogComponent,
  ],
  templateUrl: './requirement-links.component.html',
  styleUrl: './requirement-links.component.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0' },
})
export class RequirementLinksComponent {
  protected readonly store = inject(RequirementCoverageStore);
  protected readonly editor = inject(RequirementEditorStore);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly requirementId = input<string | null>(null);

  protected readonly copy = COPY;

  protected readonly linkOpen = signal(false);
  protected readonly viewTarget = signal<RequirementCoverageTargetDto | null>(null);
  protected readonly unlinkTarget = signal<RequirementCoverageTargetDto | null>(null);
  protected readonly viewCase = signal<RequirementCoverageCaseDto | null>(null);
  // Announced until another requirement opens; a late success for a previous one is ignored.
  protected readonly linkStatus = linkedSignal<
    string | null,
    'added' | 'removed' | 'relinked' | 'dismissed' | null
  >({
    source: this.requirementId,
    computation: () => null,
  });
  /** The stale link open in the review dialog. */
  protected readonly reviewing = linkedSignal<
    string | null,
    { readonly linkId: string; readonly mode: LinkReviewMode } | null
  >({
    source: this.requirementId,
    computation: () => null,
  });
  private confirmedUnlink = false;
  private linkingFor: string | null = null;
  private confirmedLink = false;
  private reviewedLink: {
    readonly linkId: string;
    readonly mode: LinkReviewMode;
    readonly requirementId: string | null;
    saved: boolean;
  } | null = null;

  protected readonly canUnlink = computed(
    () => this.store.route.canWrite() && this.store.viewport.canMutate() && !this.editor.removed(),
  );
  protected readonly headNo = computed(() => this.store.view()?.head_version_no ?? null);
  protected readonly truncated = computed(() => this.store.view()?.targets_truncated === true);
  protected readonly requestStatus = computed(() => {
    const status = this.store.status();
    return status === 'idle' ? 'loading' : status;
  });

  private readonly heading = viewChild<ElementRef<HTMLElement>>('linksHeading');
  private readonly targetTypeCell = viewChild.required<TargetCell>('targetTypeCell');
  private readonly targetIdCell = viewChild.required<TargetCell>('targetIdCell');
  private readonly targetStatusCell = viewChild.required<TargetCell>('targetStatusCell');
  private readonly targetActionsCell = viewChild.required<TargetCell>('targetActionsCell');
  private readonly caseCodeCell = viewChild.required<CaseCell>('caseCodeCell');
  private readonly caseApprovalCell = viewChild.required<CaseCell>('caseApprovalCell');
  private readonly caseTitleCell = viewChild.required<CaseCell>('caseTitleCell');
  private readonly casePathCell = viewChild.required<CaseCell>('casePathCell');
  private readonly caseAutomatedCell = viewChild.required<CaseCell>('caseAutomatedCell');
  private readonly caseResultCell = viewChild.required<CaseCell>('caseResultCell');
  private readonly caseActionsCell = viewChild.required<CaseCell>('caseActionsCell');

  protected readonly targetColumns = computed<DataTableColumn<RequirementCoverageTargetDto>[]>(
    () => [
      {
        id: 'type',
        header: COPY.colType,
        role: 'text',
        cell: (t) => this.typeText(t),
        cellTemplate: this.targetTypeCell(),
      },
      {
        id: 'id',
        header: COPY.colId,
        role: 'identity',
        cell: (t) => t.checklist_item_id ?? t.manual_test_case_id ?? '',
        cellTemplate: this.targetIdCell(),
      },
      { id: 'pinned', header: COPY.colPinned, role: 'number', cell: (t) => t.version_no },
      { id: 'current', header: COPY.colCurrent, role: 'number', cell: () => this.headNo() ?? '' },
      {
        id: 'status',
        header: COPY.colStatus,
        role: 'status',
        cell: (t) => this.statusText(t),
        cellTemplate: this.targetStatusCell(),
        overflow: 'wrap',
      },
      {
        id: 'actions',
        header: COPY.colActions,
        role: 'actions',
        cell: () => '',
        cellTemplate: this.targetActionsCell(),
        width: { min: 'max-content' },
      },
    ],
  );

  protected readonly caseColumns = computed<DataTableColumn<RequirementCoverageCaseDto>[]>(() => [
    {
      id: 'code',
      header: COPY.colCode,
      role: 'identity',
      cell: (c) => c.code,
      cellTemplate: this.caseCodeCell(),
    },
    {
      id: 'title',
      header: COPY.colTitle,
      role: 'text',
      // Names the case: it takes the spare width and follows the code on a record card.
      priority: 'primary',
      cell: (c) => c.title,
      cellTemplate: this.caseTitleCell(),
    },
    {
      id: 'approval',
      header: COPY.colApproval,
      role: 'status',
      cell: approvalLabel,
      cellTemplate: this.caseApprovalCell(),
    },
    {
      id: 'path',
      header: COPY.colLinkPath,
      role: 'text',
      cell: pathLabel,
      cellTemplate: this.casePathCell(),
    },
    {
      id: 'automated',
      header: COPY.colAutomated,
      role: 'text',
      cell: (c) => automatedDisclosure(c.automated_case_ids),
      cellTemplate: this.caseAutomatedCell(),
    },
    {
      id: 'result',
      header: COPY.colResult,
      role: 'status',
      cell: (c) => caseResult(c).label,
      cellTemplate: this.caseResultCell(),
    },
    {
      id: 'actions',
      header: COPY.colActions,
      role: 'actions',
      cell: () => '',
      cellTemplate: this.caseActionsCell(),
      width: { min: 'max-content' },
    },
  ]);

  protected readonly targetKey = (t: RequirementCoverageTargetDto): string => t.link_id;
  protected readonly caseKey = (c: RequirementCoverageCaseDto): string => c.case_id;
  protected readonly approvalText = approvalLabel;
  protected readonly pathText = pathLabel;
  protected readonly automatedText = automatedDisclosure;
  protected readonly caseResult = caseResult;

  protected approvalTone(c: RequirementCoverageCaseDto): StatusTone {
    if (c.state === 'approved') return 'success';
    return c.state === 'retired' ? 'neutral' : 'info';
  }

  protected typeText(t: RequirementCoverageTargetDto): string {
    return t.checklist_item_id ? COPY.typeChecklistItem : COPY.typeManualCase;
  }

  protected targetName(t: RequirementCoverageTargetDto): string {
    return COPY.targetName(
      this.typeText(t),
      t.checklist_item_id ?? t.manual_test_case_id ?? '',
      t.version_no,
    );
  }

  protected staleText(t: RequirementCoverageTargetDto): string {
    const pinned = COPY.pinnedVersion.replace('{{version}}', String(t.version_no));
    const current = COPY.currentVersion.replace('{{version}}', String(this.headNo() ?? ''));
    return `${pinned} · ${current} · ${COPY.requirementChanged}`;
  }

  protected readonly linkState = linkState;

  protected statusText(t: RequirementCoverageTargetDto): string {
    const state = linkState(t);
    if (state === 'current') return COPY.current;
    return state === 'changed' ? this.staleText(t) : COPY.needsReview;
  }

  protected openReview(t: RequirementCoverageTargetDto, mode: LinkReviewMode): void {
    this.reviewedLink = {
      linkId: t.link_id,
      mode,
      requirementId: this.requirementId(),
      saved: false,
    };
    this.linkStatus.set(null);
    this.reviewing.set({ linkId: t.link_id, mode });
  }

  protected onReviewed(): void {
    if (this.reviewedLink) this.reviewedLink.saved = true;
    this.reviewing.set(null);
  }

  /** A save in flight keeps its dialog; only the save itself, or leaving the requirement, closes it. */
  protected readonly allowReviewClose = (): boolean =>
    this.reviewing() === null || !this.store.linkBusy();

  protected onReviewState(state: string): void {
    if (state === 'closed') this.reviewing.set(null);
  }

  /** Runs after the dialog returned focus to the row button, which a save or re-read can remove. */
  protected onReviewClosed(): void {
    const reviewed = this.reviewedLink;
    this.reviewedLink = null;
    if (!reviewed || reviewed.requirementId !== this.requirementId()) return;
    if (reviewed.saved) {
      this.linkStatus.set(reviewed.mode === 'relink' ? 'relinked' : 'dismissed');
    } else if (document.activeElement && document.activeElement !== document.body) {
      return;
    }
    // A relinked row leaves the stale-only list; otherwise the row's view action stays.
    const gone = reviewed.saved && reviewed.mode === 'relink' && this.store.staleOnly();
    const row = gone
      ? null
      : this.host.nativeElement.querySelector<HTMLElement>(
          `[data-target-view][data-link="${reviewed.linkId}"]`,
        );
    (row ?? this.heading()?.nativeElement)?.focus();
  }

  protected openLink(): void {
    this.linkingFor = this.requirementId();
    this.linkStatus.set(null);
    this.linkOpen.set(true);
  }

  protected onLinked(): void {
    this.confirmedLink = true;
    this.linkOpen.set(false);
  }

  /** The open modal hides the page from screen readers, so success is written only once it closed. */
  protected onLinkClosed(): void {
    if (!this.confirmedLink) return;
    this.confirmedLink = false;
    if (this.linkingFor === this.requirementId()) this.linkStatus.set('added');
  }

  protected onUnlinkState(state: string): void {
    if (state === 'closed') this.unlinkTarget.set(null);
  }

  /** Runs after the dialog returned focus to the row action, which a confirmed unlink removes. */
  protected onUnlinkClosed(): void {
    if (!this.confirmedUnlink) return;
    this.confirmedUnlink = false;
    this.heading()?.nativeElement.focus();
  }

  protected async unlink(): Promise<void> {
    const target = this.unlinkTarget();
    if (!target) return;
    this.confirmedUnlink = true;
    this.unlinkTarget.set(null);
    this.linkStatus.set(null);
    const requirementId = this.requirementId();
    const removed = await this.store.unlink(target.link_id);
    if (removed && requirementId === this.requirementId()) this.linkStatus.set('removed');
  }
}

function approvalLabel(c: RequirementCoverageCaseDto): string {
  if (c.state === 'approved') return COPY.approvalApproved;
  return c.state === 'retired' ? COPY.approvalRetired : COPY.approvalDraft;
}

/** The store refuses a response whose status is unknown or contradicts its availability. */
function caseResult(c: RequirementCoverageCaseDto): (typeof CASE_RESULTS)[CaseResultKey] {
  return CASE_RESULTS[c.latest_result?.status ?? 'not_executed'];
}

function pathLabel(c: RequirementCoverageCaseDto): string {
  if (c.link_path === 'both') return COPY.pathBoth;
  return c.link_path === 'via_item' ? COPY.pathViaItem : COPY.pathDirect;
}

function automatedDisclosure(ids: readonly string[]): string {
  if (ids.length === 0) return COPY.noAutomated;
  const shown = ids.slice(0, 2);
  const rest = ids.length - shown.length;
  return rest > 0
    ? `${shown.join(', ')} ${COPY.moreAutomated.replace('{{count}}', String(rest))}`
    : shown.join(', ');
}
