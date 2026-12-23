import {
  afterNextRender,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  Injector,
  linkedSignal,
  resource,
  viewChild,
  type TemplateRef,
} from '@angular/core';
import type { RoleProfile, RoleProfileVersionSummary } from '@evidgate/sdk';
import { HlmCard, HlmCardContent, HlmCardHeader, HlmCardTitle } from '@evidgate/ui/card';

import { isApiRequestError } from '../../../core/http/api-error';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import {
  DataTableComponent,
  type DataTableCellContext,
  type DataTableColumn,
} from '../../../shared/ui/data-table';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { RowActionComponent } from '../../../shared/ui/data-table/row-action.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { CopyableIdentifierComponent } from '../../../shared/ui/values/copyable-identifier.component';
import { VersionDiffRowsComponent, type VersionDiffRow } from '../version-diff-rows.component';
import { createCursorPages } from './cursor-pages';
import { RoleProfileEditorStore } from './role-profile-editor.store';
import { RoleProfileFactsComponent } from './role-profile-facts.component';
import { RoleProfileProvenanceComponent } from './role-profile-provenance.component';
import { FIELD_LABELS, kindsLabel, languageLabel, readable } from './role-profiles.model';

type Cell = TemplateRef<DataTableCellContext<RoleProfileVersionSummary>> | undefined;

function diffRows(before: RoleProfile, after: RoleProfile): readonly VersionDiffRow[] {
  const notSet = $localize`:@@authoring.role-profiles.not-set:Not set`;
  const state = (profile: RoleProfile): string =>
    profile.retired
      ? $localize`:@@authoring.role-profiles.retired:Retired`
      : $localize`:@@authoring.role-profiles.active:Active`;
  const values = (profile: RoleProfile): readonly (readonly [string, string, string])[] => [
    ['name', FIELD_LABELS.name, profile.content.name],
    ['description', FIELD_LABELS.description, profile.content.description || notSet],
    ['language', FIELD_LABELS.language, languageLabel(profile.content.language)],
    [
      'allowed_output_kinds',
      FIELD_LABELS.allowed_output_kinds,
      kindsLabel(profile.content.allowed_output_kinds),
    ],
    [
      'style_instructions',
      FIELD_LABELS.style_instructions,
      profile.content.style_instructions || notSet,
    ],
    ['retired', $localize`:@@authoring.role-profiles.column-status:Status`, state(profile)],
  ];
  const old = values(before);
  return values(after).map(([key, label, value], index) => {
    const previous = old[index]?.[2] ?? notSet;
    return { key, label, before: previous, after: value, changed: previous !== value };
  });
}

/** Saved versions, newest first; an inspected or compared version is read and never edited. */
@Component({
  selector: 'app-role-profile-history',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    AbsoluteTimeComponent,
    CopyableIdentifierComponent,
    DataTableComponent,
    DataTablePagerComponent,
    HlmCard,
    HlmCardContent,
    HlmCardHeader,
    HlmCardTitle,
    RequestStateComponent,
    RoleProfileFactsComponent,
    RoleProfileProvenanceComponent,
    RowActionComponent,
    VersionDiffRowsComponent,
  ],
  host: { class: 'block min-w-0' },
  templateUrl: './role-profile-history.component.html',
})
export class RoleProfileHistoryComponent {
  private readonly store = inject(RoleProfileEditorStore);
  private readonly injector = inject(Injector);
  private readonly detailHeading = viewChild<ElementRef<HTMLElement>>('detailHeading');
  private readonly diffHeading = viewChild<ElementRef<HTMLElement>>('diffHeading');
  private readonly timeCell = viewChild<Cell>('timeCell');
  private readonly authorCell = viewChild<Cell>('authorCell');
  private readonly actionCell = viewChild<Cell>('actionCell');
  protected readonly authorLabel = $localize`:@@authoring.role-profiles.author:Author membership`;
  protected readonly caption = $localize`:@@authoring.role-profiles.history-caption:Saved versions of this profile`;
  protected readonly viewLabel = (version: number): string =>
    $localize`:@@authoring.role-profiles.view-version:View version ${version}:VERSION:`;
  protected readonly selectLabel = (version: number): string =>
    $localize`:@@authoring.role-profiles.select-version:Select version ${version}:VERSION: for comparison`;
  protected readonly compareLabel = (version: number): string =>
    $localize`:@@authoring.role-profiles.compare-version:Compare with version ${version}:VERSION:`;

  /** A new head version starts the walk again, so the appended row is shown. */
  private readonly walk = computed(
    () => {
      const scope = this.store.scope();
      const id = this.store.profileId();
      const head = this.store.base()?.version_no;
      return scope && id && head ? { project: scope.project, id, head } : undefined;
    },
    { equal: (left, right) => JSON.stringify(left) === JSON.stringify(right) },
  );
  protected readonly pages = createCursorPages({
    scope: this.walk,
    load: (walk, cursor, size, signal) =>
      this.store.data.versions(walk.project, walk.id, cursor, signal, size),
  });
  protected readonly viewedNo = linkedSignal({
    source: this.store.visit,
    computation: (): number | null => null,
  });
  protected readonly selectedNo = linkedSignal({
    source: this.store.visit,
    computation: (): number | null => null,
  });
  protected readonly comparedNo = linkedSignal({
    source: this.selectedNo,
    computation: (): number | null => null,
  });
  protected readonly viewed = this.versionResource(this.viewedNo);
  protected readonly baseline = this.versionResource(
    computed(() => (this.comparedNo() === null ? null : this.selectedNo())),
  );
  protected readonly compared = this.versionResource(this.comparedNo);

  protected readonly comparison = computed(() => {
    if (!this.baseline.hasValue() || !this.compared.hasValue()) return null;
    const pair = [this.baseline.value(), this.compared.value()].sort(
      (left, right) => left.version_no - right.version_no,
    );
    const [before, after] = pair;
    return before && after ? { before, after, rows: diffRows(before, after) } : null;
  });
  protected readonly viewedError = computed(() => {
    const error = this.viewed.error();
    return isApiRequestError(error) ? error.error : null;
  });
  protected readonly comparisonError = computed(() => {
    const error = this.baseline.error() ?? this.compared.error();
    return isApiRequestError(error) ? error.error : null;
  });

  protected readonly rowId = (row: RoleProfileVersionSummary): number => row.version_no;
  protected readonly columns = computed<readonly DataTableColumn<RoleProfileVersionSummary>[]>(
    () => [
      {
        id: 'version',
        header: $localize`:@@authoring.role-profiles.column-version:Version`,
        cell: (row) => row.version_no,
        role: 'number',
        priority: 'primary',
        align: 'end',
        width: readable(9),
      },
      {
        id: 'status',
        header: $localize`:@@authoring.role-profiles.column-status:Status`,
        cell: (row) =>
          row.retired
            ? $localize`:@@authoring.role-profiles.retired:Retired`
            : $localize`:@@authoring.role-profiles.active:Active`,
        role: 'text',
        width: readable(13),
      },
      {
        id: 'author',
        header: this.authorLabel,
        cell: (row) => row.author_membership_id,
        role: 'identity',
        overflow: 'wrap',
        width: readable(18),
        ...this.templated(this.authorCell()),
      },
      {
        id: 'time',
        header: $localize`:@@authoring.role-profiles.saved-at:Saved at (UTC)`,
        cell: (row) => row.created_at,
        role: 'date',
        width: readable(14),
        ...this.templated(this.timeCell()),
      },
      {
        id: 'actions',
        header: $localize`:@@authoring.role-profiles.column-actions:Inspection`,
        cell: () => '',
        role: 'actions',
        width: readable(14),
        ...this.templated(this.actionCell()),
      },
    ],
  );

  protected view(version: number): void {
    this.viewedNo.set(version);
    this.focusAfterRender(this.detailHeading);
  }

  protected compareWith(version: number): void {
    if (this.selectedNo() === null || this.selectedNo() === version) return;
    this.comparedNo.set(version);
    this.focusAfterRender(this.diffHeading);
  }

  private versionResource(versionNo: () => number | null) {
    return resource({
      params: () => {
        const scope = this.store.scope();
        const id = this.store.profileId();
        const version = versionNo();
        return scope && id && version !== null
          ? { project: scope.project, id, version }
          : undefined;
      },
      loader: ({ params, abortSignal }) =>
        this.store.data.read(params.project, params.id, params.version, abortSignal),
    });
  }

  private focusAfterRender(target: () => ElementRef<HTMLElement> | undefined): void {
    afterNextRender(() => target()?.nativeElement.focus(), { injector: this.injector });
  }

  private templated(cellTemplate: Cell) {
    return cellTemplate ? { cellTemplate } : {};
  }
}
