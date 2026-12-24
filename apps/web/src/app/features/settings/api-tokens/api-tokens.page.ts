import { rowsDuringFetch } from '../../../shared/ui/data-table/rows-during-fetch';
import { formatNumber } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  linkedSignal,
  LOCALE_ID,
  untracked,
} from '@angular/core';
import { takeUntilDestroyed, toSignal } from '@angular/core/rxjs-interop';
import {
  ActivatedRoute,
  NavigationCancel,
  NavigationEnd,
  NavigationError,
  NavigationSkipped,
  NavigationStart,
  Router,
} from '@angular/router';
import { combineLatest, filter, map } from 'rxjs';
import { HlmButton } from '@evidgate/ui/button';
import { HlmSelectImports } from '@evidgate/ui/select';
import { HlmLabel } from '@evidgate/ui/label';
import { NotFoundPatternComponent } from '../../../shared/ui/states/not-found-pattern.component';
import { DataTablePagerComponent } from '../../../shared/ui/data-table/data-table-pager.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { ApiTokenListComponent } from './api-token-list.component';
import { API_TOKENS_COPY } from './api-tokens.copy';
import { ApiTokensStore } from './api-tokens.store';
import type { ApiTokenView } from '@evidgate/sdk';
import { ApiTokenCreateDialogComponent } from './api-token-create-dialog.component';
import { ApiTokenRevokeDialogComponent } from './api-token-revoke-dialog.component';
import { API_TOKENS_WRITE_COPY } from './api-tokens-write.copy';
import { retryReadyFor } from '../settings-retry-ready';
import { SectionHeaderImports } from '../../../shared/ui/page-header';
import { ShellIconComponent } from '../../../shell/layout/shell-icon.component';
import { DesktopMutationDirective } from '../../../shared/ui/narrow/desktop-mutation.directive';
import { DesktopRequiredNoticeComponent } from '../../../shared/ui/narrow/desktop-required-notice.component';
import { NarrowMutationPolicy } from '../../../shared/ui/narrow/narrow-mutation-policy';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';

@Component({
  selector: 'app-api-tokens-page',
  imports: [
    HlmButton,
    HlmSelectImports,
    SectionHeaderImports,
    ShellIconComponent,
    DesktopMutationDirective,
    DesktopRequiredNoticeComponent,
    HlmLabel,
    RequestStateComponent,
    NotFoundPatternComponent,
    DataTablePagerComponent,
    ApiTokenListComponent,
    ApiTokenCreateDialogComponent,
    ApiTokenRevokeDialogComponent,
  ],
  providers: [ApiTokensStore],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'block min-w-0 text-sm text-foreground wrap-anywhere' },
  template: `
    <header class="flex min-w-0 items-start gap-3">
      <span
        class="grid size-12 shrink-0 place-items-center rounded-lg bg-(--eg-accent-soft) text-(--eg-accent)"
      >
        <app-shell-icon [name]="'shield-check'" class="size-6" />
      </span>
      <app-section-header
        class="min-w-0 grow"
        tabindex="-1"
        [title]="copy.title"
        [description]="subtitle()"
      >
        @if (store.canWrite() && store.scope() && store.phase() !== 'forbidden') {
          <button
            *appDesktopMutation
            appSectionHeaderActions
            hlmBtn
            type="button"
            data-api-create
            [disabled]="store.creating() || store.revoking()"
            (click)="openCreate()"
          >
            <app-shell-icon [name]="'key'" />
            {{ copy.create }}
          </button>
        }
      </app-section-header>
    </header>
    @if (store.session.projects().length > 0) {
      <div
        class="my-4 flex min-w-0 flex-wrap items-center justify-between gap-3 border-b border-border py-3"
      >
        <div class="flex min-w-0 flex-wrap items-baseline gap-2">
          <label hlmLabel for="api-tokens-project">{{ copy.projectFilter }}</label>
          <p
            id="api-tokens-project-value"
            class="m-0 font-semibold wrap-anywhere"
            [textContent]="projectLabel(store.selectedProject())"
          ></p>
        </div>
        <hlm-select
          class="w-full min-w-0 max-w-full sm:w-64"
          [value]="store.selectedProject()"
          [itemToString]="projectLabel"
          (valueChange)="selectProject($event)"
        >
          <hlm-select-trigger
            [buttonId]="'api-tokens-project'"
            [aria-describedby]="'api-tokens-project-value'"
            class="min-h-(--eg-control-md) w-full min-w-0 whitespace-normal pointer-coarse:min-h-(--eg-control-touch)"
          >
            <hlm-select-value [placeholder]="copy.project" />
          </hlm-select-trigger>
          <hlm-select-content *hlmSelectPortal [aria-label]="copy.project">
            @for (project of store.session.projects(); track project.id) {
              <hlm-select-item class="whitespace-normal wrap-anywhere" [value]="project.id">{{
                project.name
              }}</hlm-select-item>
            }
          </hlm-select-content>
        </hlm-select>
      </div>
    }
    @if (store.canWrite() && store.scope() && store.phase() !== 'forbidden') {
      <app-desktop-required-notice />
    } @else if (!store.canWrite() && store.scope() && showServedPage()) {
      <p
        class="my-4 border-b border-border pb-3 text-xs text-muted-foreground"
        i18n="@@settings.read-only"
      >
        Read-only. You don’t have permission to make changes here.
      </p>
    }
    @if (store.phase() === 'forbidden') {
      <app-not-found-pattern />
    } @else {
      <app-request-state
        [tableLoading]="true"
        [status]="status() === 'loading' && displayRows().length ? 'ready' : status()"
        [error]="store.loadError()"
        [emptyIcon]="'navKey'"
        [empty]="store.phase() === 'empty'"
        [emptyTitle]="copy.emptyTitle"
        [emptyDescription]="store.selectedProject() ? copy.emptyDescription : copy.noProjects"
        [retryEligible]="retryReady() && (store.loadError()?.retryable ?? false)"
        (retry)="reload()"
      >
        <app-api-token-list
          [fetching]="store.pageResource.isLoading()"
          [rows]="displayRows()"
          [canWrite]="store.canWrite()"
          [busy]="store.creating() || store.revoking() || store.pageResource.isLoading()"
          (revoke)="revokeSelection.set($event)"
        />
      </app-request-state>
      @if (store.visiblePage() && store.loadError()) {
        <app-request-state
          [status]="'error'"
          [error]="store.loadError()"
          [retryEligible]="retryReady() && (store.loadError()?.retryable ?? false)"
          (retry)="reload()"
        />
      }
      @if (store.scope()) {
        <app-data-table-pager
          [page]="store.page()"
          [pageSize]="store.pageSize()"
          [count]="store.rows().length"
          [hasNext]="store.hasNext()"
          [busy]="store.pageResource.isLoading() || !retryReady()"
          [fetching]="store.pageResource.isLoading()"
          [recovering]="!!store.visiblePage() && !!store.loadError()"
          (previous)="previous()"
          (next)="next()"
          (pageSizeChange)="changePageSize($event)"
        />
        @if (store.cursor() && store.page() === 1) {
          <button
            hlmBtn
            [variant]="'outline'"
            type="button"
            data-api-first
            [disabled]="store.pageResource.isLoading()"
            (click)="first()"
          >
            {{ copy.first }}
          </button>
        }
      }
    }
    <p role="status">{{ revoked() ? writeCopy.revoked : '' }}</p>
    @if (store.createOpen()) {
      <app-api-token-create-dialog />
    }
    @if (store.canWrite() && revokeSelection(); as row) {
      <app-api-token-revoke-dialog
        [row]="row"
        (dismissed)="revokeSelection.set(null)"
        (completed)="onRevoked()"
      />
    }
  `,
})
export class ApiTokensPage {
  protected readonly store = inject(ApiTokensStore);

  private readonly viewport = inject(NarrowMutationPolicy);

  private readonly router = inject(Router);

  private readonly route = inject(ActivatedRoute);
  private readonly locale = inject(LOCALE_ID);

  protected readonly projectLabel = (value: unknown): string =>
    this.store.session.projects().find((project) => project.id === value)?.name ?? '';
  /**
   * The organization the URL names above this page. The org id sits on an ancestor route of this
   * tab, so it is read from the whole chain instead of this leaf's own parameters.
   */
  private readonly activatedOrg = toSignal(
    combineLatest(this.route.pathFromRoot.map((link) => link.paramMap)).pipe(
      map((params) => params.find((param) => param.has('orgId'))?.get('orgId') ?? null),
    ),
    { initialValue: null },
  );
  /**
   * `true` from `NavigationStart` to the event that settles it. A transition in flight owns the
   * URL: it has not activated its routes yet, so a write made now resolves against the route it is
   * leaving, and the router would abandon the transition to follow that write.
   */
  private readonly transitionInFlight = toSignal(
    this.router.events.pipe(
      filter(
        (event) =>
          event instanceof NavigationStart ||
          event instanceof NavigationEnd ||
          event instanceof NavigationCancel ||
          event instanceof NavigationError ||
          event instanceof NavigationSkipped,
      ),
      map((event) => event instanceof NavigationStart),
    ),
    { initialValue: false },
  );
  /**
   * The store resolved an organization the URL above this page does not name. Writing now would
   * put that scope's project into the page this one is leaving.
   */
  private readonly foreignScope = computed(() => {
    const activated = this.activatedOrg();
    const resolved = this.store.session.currentOrg()?.id ?? null;
    return activated !== null && resolved !== activated;
  });
  protected readonly copy = API_TOKENS_COPY;
  protected readonly displayRows = rowsDuringFetch(
    this.store.scope,
    this.store.pageResource.isLoading,
    this.store.rows,
  );
  protected readonly showServedPage = computed(
    () =>
      this.store.phase() === 'success' ||
      this.store.phase() === 'empty' ||
      (this.store.pageResource.isLoading() && this.displayRows().length > 0),
  );
  protected readonly subtitle = computed(() => {
    if (!this.showServedPage()) return this.copy.description;
    return [
      escapeFormatChars(this.projectLabel(this.store.selectedProject())),
      `${this.copy.directory}: ${formatNumber(this.displayRows().length, this.locale)}`,
      $localize`:@@settings.count-on-page:On this page`,
      this.copy.order,
    ]
      .filter(Boolean)
      .join(' · ');
  });
  protected readonly status = computed<'loading' | 'ready' | 'error'>(() => {
    const phase = this.store.phase();
    return phase === 'loading' ? 'loading' : phase === 'error' ? 'error' : 'ready';
  });
  protected readonly retryReady = retryReadyFor(this.store.loadError);
  protected readonly writeCopy = API_TOKENS_WRITE_COPY;
  // A revoke confirmation names a row of one project's list, so a scope that moves closes it
  // instead of offering that row against another project.
  protected readonly revokeSelection = linkedSignal<ApiTokenView | null>(() => {
    this.store.scope();
    this.store.canWrite();
    return null;
  });
  protected readonly revoked = linkedSignal(() => {
    this.store.scope();
    return false;
  });
  /** The first render restates what the store already read from the URL, so it owes no write. */
  private urlWritten = false;
  /**
   * The click a URL write answers. A project pick or a page move is a place the user can return
   * to, so it gets its own history entry; everything else (a retired cursor, a scope that resolved
   * late) repairs the entry the user is already on instead of stacking another one.
   */
  private historyIntent: 'project' | 'page' | null = null;

  constructor() {
    // Whatever ends a navigation hands the page back to the URL; a Next held until now kept its
    // cursor against a re-emission of the entry it was leaving.
    this.router.events
      .pipe(
        filter(
          (event) =>
            event instanceof NavigationEnd ||
            event instanceof NavigationCancel ||
            event instanceof NavigationError ||
            event instanceof NavigationSkipped,
        ),
        takeUntilDestroyed(),
      )
      .subscribe(() => this.store.settleMove());
    // The URL carries the project with its cursor. A create, a dismissed ambiguous create or a
    // revoke conflict sends the list back to page one, so the URL has to drop the cursor too;
    // otherwise a reload restores a page whose row has gone.
    effect(() => {
      const project = this.store.selectedProject();
      const cursor = this.store.cursor() ?? null;
      // Both facts are tracked, so the write happens by itself once the transition lands and the
      // two organizations agree again.
      const held = this.transitionInFlight() || this.foreignScope();
      untracked(() => {
        // Counted on every run, held or not: a first run held back by a transition must not spend
        // the one write the page owes a scope that resolved after it opened.
        const firstRun = !this.urlWritten;
        this.urlWritten = true;
        if (held) {
          // A click whose transition was overtaken keeps no claim on the next write.
          this.historyIntent = null;
          return;
        }
        if (firstRun) return;
        this.syncQuery(project, cursor);
      });
    });
  }

  protected openCreate(): void {
    if (this.viewport.allowsMutation()) this.store.openCreate();
  }

  protected selectProject(value: unknown): void {
    if (typeof value !== 'string') return;
    const before = this.store.selectedProject();
    this.historyIntent = 'project';
    this.store.selectProject(value);
    // The store refuses an id its list does not hold and ignores the project already selected; a
    // click that changes nothing lends no claim to a write that comes later.
    if (this.store.selectedProject() === before) this.historyIntent = null;
  }

  protected reload(): void {
    if (this.retryReady()) this.store.reload();
  }

  protected next(): void {
    const before = this.store.cursor();
    this.historyIntent = 'page';
    this.store.next();
    // On the last page `next()` moves nothing, so a click the store ignored claims nothing either.
    if (this.store.cursor() === before) this.historyIntent = null;
  }

  protected previous(): void {
    const before = this.store.cursor();
    this.historyIntent = 'page';
    this.store.previous();
    if (this.store.cursor() === before) this.historyIntent = null;
  }

  protected changePageSize(size: number): void {
    const before = this.store.pageSize();
    this.historyIntent = 'page';
    this.store.setPageSize(size);
    if (this.store.pageSize() === before) this.historyIntent = null;
  }
  protected first(): void {
    const before = this.store.cursor();
    this.historyIntent = 'page';
    this.store.setCursor(undefined);
    if (this.store.cursor() === before) this.historyIntent = null;
  }

  protected onRevoked(): void {
    this.revoked.set(true);
  }

  /**
   * The project is written with the cursor: a cursor alone names a page of an unknown list, so a
   * shared or restored URL would page through another project's tokens.
   */
  private syncQuery(project: string | null, cursor: string | null): void {
    const intent = this.historyIntent;
    this.historyIntent = null;
    const current = this.store.query?.();
    if (
      (current?.get('project') ?? null) === project &&
      (current?.get('cursor') ?? null) === cursor
    )
      return;
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { project, cursor },
      queryParamsHandling: 'merge',
      // Only a click is a destination of its own; a write with no click behind it corrects the
      // entry the user is already on, so Back does not walk through the page's own repairs.
      replaceUrl: intent === null,
    });
  }
}
