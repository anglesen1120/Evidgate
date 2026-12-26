import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  LOCALE_ID,
  viewChild,
  type TemplateRef,
} from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import type { RolePromptTemplate, RoleProfileSummary } from '@evidgate/sdk';
import { HlmBadge } from '@evidgate/ui/badge';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardContent, HlmCardHeader, HlmCardTitle } from '@evidgate/ui/card';

import { isAiKindOffered } from '../../../shared/ai/run-result-kinds';
import { AbsoluteTimeComponent } from '../../../shared/time/absolute-time.component';
import {
  DataTableComponent,
  type DataTableCellContext,
  type DataTableColumn,
} from '../../../shared/ui/data-table';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { DesktopRequiredNoticeComponent } from '../../../shared/ui/narrow';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import { EmptyPatternComponent } from '../../../shared/ui/states/empty-pattern.component';
import { ForbiddenPatternComponent } from '../../../shared/ui/states/forbidden-pattern.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import { aiSettingsLink, roleProfilesLink } from './role-profile-scope';
import { RoleProfileSeedsComponent } from './role-profile-seeds.component';
import { copyLocale, reasonMessage } from './role-profiles.copy';
import { kindLabel, kindsLabel, languageLabel, readable } from './role-profiles.model';
import { RoleProfilesStore } from './role-profiles.store';

type Cell = TemplateRef<DataTableCellContext<RoleProfileSummary>> | undefined;

@Component({
  selector: 'app-role-profiles-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  providers: [RoleProfilesStore],
  imports: [
    AbsoluteTimeComponent,
    DataTableComponent,
    DataTablePagerComponent,
    DesktopRequiredNoticeComponent,
    EmptyPatternComponent,
    ForbiddenPatternComponent,
    HlmBadge,
    HlmButton,
    HlmCard,
    HlmCardContent,
    HlmCardHeader,
    HlmCardTitle,
    PageHeaderComponent,
    RequestStateComponent,
    RoleProfileSeedsComponent,
    RouterLink,
  ],
  templateUrl: './role-profiles.page.html',
})
export class RoleProfilesPage {
  protected readonly store = inject(RoleProfilesStore);
  private readonly router = inject(Router);
  private readonly locale = copyLocale(inject(LOCALE_ID));
  private readonly entryActive = inject(ENTRY_ACTIVE);
  private destroyed = false;
  protected readonly escape = escapeFormatChars;
  protected readonly title = $localize`:@@authoring.role-profiles.title:Role profiles`;
  protected readonly description = $localize`:@@authoring.role-profiles.description:Choose who generated items are written as: this project's custom profiles, or a copy of a platform template.`;
  protected readonly caption = $localize`:@@authoring.role-profiles.table-caption:Custom role profiles`;
  protected readonly emptyTitle = $localize`:@@authoring.role-profiles.empty-title:No custom profiles yet`;
  protected readonly emptyHelp = $localize`:@@authoring.role-profiles.empty-help:Clone a platform template below, or create a profile from scratch.`;
  protected readonly emptyPageTitle = $localize`:@@authoring.role-profiles.empty-page:No profiles on this page`;
  private readonly nameCell = viewChild<Cell>('nameCell');
  private readonly statusCell = viewChild<Cell>('statusCell');
  private readonly timeCell = viewChild<Cell>('timeCell');

  protected readonly narrow = this.store.viewport.narrow;
  protected readonly back = computed(() => {
    const scope = this.store.scope();
    return scope ? aiSettingsLink(scope) : null;
  });
  protected readonly createLink = computed(() => {
    const scope = this.store.scope();
    return scope ? roleProfilesLink(scope, 'new') : null;
  });
  /** Which card was refused: the message sits above the whole catalogue. */
  protected readonly failedTemplate = computed(() => {
    const seed = this.store.failedSeed();
    return seed
      ? {
          name: escapeFormatChars(seed.profile_defaults.name),
          kind: kindLabel(seed.output_kind),
          language: languageLabel(seed.locale),
        }
      : null;
  });
  protected readonly cloneProblem = computed(() => {
    const failure = this.store.failure();
    if (failure?.kind !== 'validation') return null;
    return reasonMessage(failure.details[0]?.reason ?? '', this.locale);
  });
  protected readonly listStatus = computed(() => {
    const pages = this.store.profiles;
    if (pages.loaded()) return 'ready';
    return pages.error() ? 'error' : 'loading';
  });
  protected readonly seedStatus = computed(() => {
    if (this.store.seeds.isLoading()) return 'loading';
    return this.store.seeds.error() ? 'error' : 'ready';
  });
  /** Only the templates whose kind this build offers: the others could not be used yet. */
  protected readonly seeds = computed(() =>
    this.store.seeds.hasValue()
      ? this.store.seeds
          .value()
          .items.filter((seed) => isAiKindOffered(seed.output_kind, this.entryActive))
      : [],
  );
  protected readonly seedsCutOff = computed(
    () => this.store.seeds.hasValue() && !this.store.seeds.value().complete,
  );
  protected readonly rowId = (row: RoleProfileSummary): string => row.id;
  protected readonly columns = computed<readonly DataTableColumn<RoleProfileSummary>[]>(() => [
    {
      id: 'name',
      header: $localize`:@@authoring.role-profiles.column-name:Name`,
      cell: (row) => escapeFormatChars(row.name),
      role: 'identity',
      priority: 'primary',
      overflow: 'wrap',
      width: readable(18),
      ...this.templated(this.nameCell()),
    },
    {
      id: 'language',
      header: $localize`:@@authoring.role-profiles.column-language:Language`,
      cell: (row) => languageLabel(row.language),
      role: 'text',
      width: readable(11),
    },
    {
      id: 'kinds',
      header: $localize`:@@authoring.role-profiles.column-kinds:Output types`,
      cell: (row) => kindsLabel(row.allowed_output_kinds),
      role: 'text',
      width: readable(18),
    },
    {
      id: 'status',
      header: $localize`:@@authoring.role-profiles.column-status:Status`,
      cell: () => '',
      role: 'text',
      width: readable(13),
      ...this.templated(this.statusCell()),
    },
    {
      id: 'version',
      header: $localize`:@@authoring.role-profiles.column-version:Version`,
      cell: (row) => row.version_no,
      role: 'number',
      align: 'end',
      width: readable(9),
    },
    {
      id: 'updated',
      header: $localize`:@@authoring.role-profiles.column-updated:Updated (UTC)`,
      cell: (row) => row.updated_at,
      role: 'date',
      width: readable(14),
      ...this.templated(this.timeCell()),
    },
  ]);

  constructor() {
    inject(DestroyRef).onDestroy(() => (this.destroyed = true));
  }

  protected profileLink(id: string): string[] | null {
    const scope = this.store.scope();
    return scope ? roleProfilesLink(scope, id) : null;
  }

  protected async clone(seed: RolePromptTemplate): Promise<void> {
    const id = await this.store.clone(seed);
    const scope = this.store.scope();
    if (id === null || !scope || this.destroyed) return;
    await this.router.navigate(roleProfilesLink(scope, id), { state: { created: true } });
  }

  private templated(cellTemplate: Cell) {
    return cellTemplate ? { cellTemplate } : {};
  }
}
