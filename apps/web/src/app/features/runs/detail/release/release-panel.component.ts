import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  input,
  output,
  TemplateRef,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardTitle } from '@evidgate/ui/card';
import { HlmIcon } from '@evidgate/ui/icon';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';
import { BrnSelectTrigger } from '@spartan-ng/brain/select';
import { DataTableComponent } from '../../../../shared/ui/data-table/data-table.component';
import type {
  DataTableCellContext,
  DataTableColumn,
} from '../../../../shared/ui/data-table/data-table-column';
import { NumberValueComponent } from '../../../../shared/ui/values/number-value.component';
import { CopyableIdentifierComponent } from '../../../../shared/ui/values/copyable-identifier.component';

import type { ApiError } from '../../../../core/http/api-error';
import { StatusPillComponent } from '../../../../shared/ui/chips/status-pill.component';
import { RetryAfterComponent } from '../../../../shared/ui/conflict';
import { ErrorPatternComponent } from '../../../../shared/ui/states/error-pattern.component';
import { ForbiddenPatternComponent } from '../../../../shared/ui/states/forbidden-pattern.component';
import { LoadingPatternComponent } from '../../../../shared/ui/states/loading-pattern.component';
import { NotFoundPatternComponent } from '../../../../shared/ui/states/not-found-pattern.component';
import { escapeFormatChars } from '../../../../shared/ui/values/ref-name-display';
import { RUN_DETAIL_NOT_PROVIDED } from '../../../../shared/run/run-value-label';
import { ENTRY_ACTIVE } from '../../../../shell/nav/entry-active';
import type {
  ReleaseComponentView,
  ReleaseDetailViewModel,
  ReleaseStatus,
} from './release-summary';

/** Release failures stay local; component bindings are narrowed to the run being viewed. */
@Component({
  selector: 'app-release-panel',
  imports: [
    RouterLink,
    HlmButton,
    HlmCard,
    HlmCardTitle,
    HlmIcon,
    HlmLabel,
    HlmSelectImports,
    BrnSelectTrigger,
    DataTableComponent,
    NumberValueComponent,
    CopyableIdentifierComponent,
    StatusPillComponent,
    RetryAfterComponent,
    LoadingPatternComponent,
    ErrorPatternComponent,
    ForbiddenPatternComponent,
    NotFoundPatternComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './release-panel.component.html',
  host: { class: 'block min-w-0 text-foreground wrap-anywhere' },
})
export class ReleasePanelComponent {
  /** A link to a screen this build does not serve would end on Not found. */
  protected readonly releasesOpen = inject(ENTRY_ACTIVE)('releases');
  protected readonly sectionSize = 'section' as const;
  protected readonly rowId = (component: ReleaseComponentView) => component.componentKey;
  private readonly componentCell =
    viewChild.required<TemplateRef<DataTableCellContext<ReleaseComponentView>>>('componentCell');
  private readonly digestCell =
    viewChild.required<TemplateRef<DataTableCellContext<ReleaseComponentView>>>('digestCell');
  private readonly environmentCell =
    viewChild.required<TemplateRef<DataTableCellContext<ReleaseComponentView>>>('environmentCell');
  readonly releases = input<readonly { releaseId: string; name: string | null }[]>([]);
  readonly selectedReleaseId = input<string | null>(null);
  readonly selectRelease = output<string>();
  /** The run being viewed: only bindings that name it mark a component. */
  readonly runId = input.required<string>();
  readonly release = input<ReleaseDetailViewModel | null>(null);
  readonly status = input<ReleaseStatus>('idle');
  readonly error = input<ApiError | null>(null);
  readonly retryEligible = input(false);
  readonly retry = output<void>();

  protected readonly display = escapeFormatChars;
  protected readonly copy = {
    title: $localize`:@@runs.detail.release.title:Release`,
    loading: $localize`:@@runs.detail.release.loading:Loading release`,
    selectLabel: $localize`:@@runs.detail.release.select-label:Releases bound to this run`,
    unbound: $localize`:@@runs.detail.release.unbound:No release bound to this run`,
    name: $localize`:@@runs.detail.release.name:Release name`,
    state: $localize`:@@runs.detail.release.state:State`,
    version: $localize`:@@runs.detail.release.version:Version`,
    boundRun: $localize`:@@runs.detail.release.bound-run:Bound run`,
    draft: $localize`:@@runs.detail.release.draft:Draft`,
    active: $localize`:@@runs.detail.release.active:Active`,
    components: $localize`:@@runs.detail.release.components:Release components`,
    component: $localize`:@@runs.detail.release.component:Component`,
    label: $localize`:@@runs.detail.release.label:Build label`,
    notProvided: RUN_DETAIL_NOT_PROVIDED,
    digest: $localize`:@@runs.detail.release.digest:Digest`,
    environment: $localize`:@@runs.detail.release.environment:Environment revision`,
    bound: $localize`:@@runs.detail.release.bound:Bound`,
    noComponents: $localize`:@@runs.detail.release.no-components:This release declares no components`,
  };
  /** The served components, or an empty list before a release lands. */
  protected readonly components = computed<readonly ReleaseComponentView[]>(
    () => this.release()?.components ?? [],
  );
  /** The label column exists only for a release that declares at least one label. */
  private readonly hasLabels = computed(() =>
    this.components().some((component) => component.label !== null),
  );
  protected readonly selectedReleaseLabel = computed(() => {
    const selected = this.releases().find(
      (binding) => binding.releaseId === this.selectedReleaseId(),
    );
    return selected ? this.releaseLabel(selected) : this.copy.selectLabel;
  });
  private readonly labelColumn: DataTableColumn<ReleaseComponentView> = {
    id: 'label',
    header: this.copy.label,
    cell: (component) => component.label ?? this.copy.notProvided,
    role: 'text',
    kind: 'name',
    priority: 'secondary',
    overflow: 'wrap',
    width: {
      min: 'calc(12ch + 2 * var(--eg-space-4))',
      preferred: 'auto',
      max: 'calc(32ch + 2 * var(--eg-space-4))',
    },
  };
  protected readonly columns = computed<readonly DataTableColumn<ReleaseComponentView>[]>(() => [
    {
      id: 'component',
      header: this.copy.component,
      cell: this.rowId,
      role: 'identity',
      kind: 'name',
      priority: 'primary',
      overflow: 'wrap',
      width: {
        min: 'calc(12ch + 2 * var(--eg-space-4))',
        preferred: '1%',
        max: 'calc(20ch + 2 * var(--eg-space-4))',
      },
      cellTemplate: this.componentCell(),
    },
    ...(this.hasLabels() ? [this.labelColumn] : []),
    {
      id: 'digest',
      header: this.copy.digest,
      cell: (component) => this.display(component.digest ?? this.copy.notProvided),
      role: 'identity',
      kind: 'identifier',
      priority: 'secondary',
      overflow: 'wrap',
      width: {
        min: 'calc(24ch + 2 * var(--eg-space-4))',
        preferred: 'auto',
        max: 'calc(32ch + 2 * var(--eg-space-4))',
      },
      cellTemplate: this.digestCell(),
    },
    {
      id: 'environment',
      header: this.copy.environment,
      cell: (component) => this.display(component.environmentRevisionId ?? this.copy.notProvided),
      role: 'identity',
      kind: 'identifier',
      priority: 'secondary',
      overflow: 'wrap',
      width: {
        min: 'calc(24ch + 2 * var(--eg-space-4))',
        preferred: 'auto',
        max: 'calc(32ch + 2 * var(--eg-space-4))',
      },
      cellTemplate: this.environmentCell(),
    },
  ]);
  /** The component keys `bound_runs` bound to the run being viewed, re-read per `runId`. */
  protected readonly boundKeys = computed<ReadonlySet<string>>(() => {
    const release = this.release();
    const runId = this.runId();
    if (release === null) return new Set<string>();
    return new Set(
      release.boundRuns.filter((binding) => binding.runId === runId).map((b) => b.componentKey),
    );
  });
  /** A release without any row naming this run renders the empty copy instead of its list. */
  protected readonly boundToRun = computed(() => this.boundKeys().size > 0);
  /** A refusal that names its own wait renders the countdown instead of the plain error panel. */
  protected readonly retryAfter = computed(() => {
    const failure = this.error();
    return failure?.kind === 'rate_limited' ||
      (failure?.kind === 'unavailable' && failure.retryAfterSeconds !== null)
      ? failure
      : null;
  });

  protected releaseLabel(binding: { releaseId: string; name: string | null }): string {
    return this.display(binding.name?.trim() ? binding.name : binding.releaseId);
  }

  protected readonly releaseItemLabel = (value: unknown): string => {
    const binding = this.releases().find((release) => release.releaseId === value);
    return binding ? this.releaseLabel(binding) : '';
  };

  protected chooseRelease(value: unknown): void {
    if (typeof value === 'string' && this.releases().some((row) => row.releaseId === value)) {
      this.selectRelease.emit(value);
    }
  }
  protected digestLabel(rawKey: string): string {
    const componentKey = this.display(rawKey);
    return $localize`:@@runs.detail.release.digest-for:Digest for component ${componentKey}:key:`;
  }
}
