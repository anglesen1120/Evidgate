import { DOCUMENT } from '@angular/common';
import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  ElementRef,
  inject,
  linkedSignal,
  untracked,
  viewChild,
} from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import type { RoleProfile } from '@evidgate/sdk';
import { HlmBadge } from '@evidgate/ui/badge';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardContent, HlmCardHeader, HlmCardTitle } from '@evidgate/ui/card';
import { HlmDialogImports, HlmDialogService } from '@evidgate/ui/dialog';
import { HlmTabsImports } from '@evidgate/ui/tabs';
import { firstValueFrom } from 'rxjs';

import type { ConflictField } from '../../../shared/ui/conflict/conflict-details';
import { ConflictDialogComponent } from '../../../shared/ui/conflict/conflict-dialog.component';
import { DesktopRequiredNoticeComponent } from '../../../shared/ui/narrow';
import { PageHeaderComponent } from '../../../shared/ui/page-header/page-header.component';
import { ForbiddenPatternComponent } from '../../../shared/ui/states/forbidden-pattern.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { escapeFormatChars } from '../../../shared/ui/values/ref-name-display';
import { RequirementLeaveDialogComponent } from '../requirements/requirement-editor-leave';
import { RoleProfileEditorStore } from './role-profile-editor.store';
import { RoleProfileFactsComponent } from './role-profile-facts.component';
import { RoleProfileFormComponent } from './role-profile-form.component';
import { RoleProfileHistoryComponent } from './role-profile-history.component';
import { RoleProfileProvenanceComponent } from './role-profile-provenance.component';
import { roleProfilesLink } from './role-profile-scope';
import { FIELD_LABELS, kindsLabel, languageLabel, type ProfileDraft } from './role-profiles.model';

/** The compared text of one side of a conflict; `null` while that side is not available. */
function conflictValues(draft: ProfileDraft | null, retired: boolean): readonly (string | null)[] {
  if (!draft) return [null, null, null, null, null, null];
  return [
    draft.name,
    draft.description,
    draft.language ? languageLabel(draft.language) : '',
    kindsLabel(draft.allowed_output_kinds),
    draft.style_instructions,
    retired
      ? $localize`:@@authoring.role-profiles.retired:Retired`
      : $localize`:@@authoring.role-profiles.active:Active`,
  ];
}

@Component({
  selector: 'app-role-profile-editor-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  providers: [RoleProfileEditorStore],
  imports: [
    ConflictDialogComponent,
    DesktopRequiredNoticeComponent,
    ForbiddenPatternComponent,
    HlmBadge,
    HlmButton,
    HlmCard,
    HlmCardContent,
    HlmCardHeader,
    HlmCardTitle,
    HlmDialogImports,
    HlmTabsImports,
    PageHeaderComponent,
    RequestStateComponent,
    RoleProfileFactsComponent,
    RoleProfileFormComponent,
    RoleProfileHistoryComponent,
    RoleProfileProvenanceComponent,
    RouterLink,
  ],
  templateUrl: './role-profile-editor.page.html',
  host: {
    '(focusin)': 'rememberFocus($event)',
    '(window:beforeunload)': 'warnUnsaved($event)',
  },
})
export class RoleProfileEditorPage {
  protected readonly store = inject(RoleProfileEditorStore);
  private readonly router = inject(Router);
  private readonly dialogs = inject(HlmDialogService);
  private readonly document = inject(DOCUMENT);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly readOnlyHeading = viewChild<ElementRef<HTMLElement>>('readOnlyHeading');
  private readonly retireButton = viewChild<ElementRef<HTMLButtonElement>>('retireButton');
  private lastFocused: Element | null = null;
  private leaving: Promise<boolean> | null = null;
  protected readonly narrow = this.store.viewport.narrow;
  protected readonly isNew = computed(() => this.store.profileId() === '');
  protected readonly tab = linkedSignal({
    source: this.store.visit,
    computation: (): string => 'profile',
  });
  /** The retired state awaiting confirmation; `null` while nothing is being confirmed. */
  protected readonly confirming = linkedSignal({
    source: this.store.visit,
    computation: (): boolean | null => null,
  });
  protected readonly listLink = computed(() => {
    const scope = this.store.scope();
    return scope ? roleProfilesLink(scope) : null;
  });
  protected readonly title = computed(() => {
    if (this.isNew()) return $localize`:@@authoring.role-profiles.new-title:New role profile`;
    const base = this.store.base();
    return base
      ? escapeFormatChars(base.content.name)
      : $localize`:@@authoring.role-profiles.editor-title:Role profile`;
  });
  protected readonly description = computed(() =>
    this.isNew()
      ? $localize`:@@authoring.role-profiles.new-description:Nothing is stored until you create the profile. It starts at version 1.`
      : $localize`:@@authoring.role-profiles.editor-description:Every save appends a version; earlier versions stay as they were.`,
  );
  protected readonly status = computed(() => {
    if (this.isNew() || this.store.base()) return 'ready';
    return this.store.head.error() ? 'error' : 'loading';
  });
  protected readonly announcement = computed(() => this.outcomeText(this.store.base()));
  protected readonly stale = computed(() => this.store.failure()?.kind === 'precondition_failed');
  protected readonly conflictFields = computed<readonly ConflictField[]>(() => {
    const server: RoleProfile | null = this.store.conflict.hasValue()
      ? this.store.conflict.value()
      : null;
    const local = conflictValues(this.store.draft(), this.store.base()?.retired ?? false);
    const current = conflictValues(server?.content ?? null, server?.retired ?? false);
    const fields = [
      ['name', FIELD_LABELS.name],
      ['description', FIELD_LABELS.description],
      ['language', FIELD_LABELS.language],
      ['allowed_output_kinds', FIELD_LABELS.allowed_output_kinds],
      ['style_instructions', FIELD_LABELS.style_instructions],
      ['retired', $localize`:@@authoring.role-profiles.column-status:Status`],
    ] as const;
    return fields.map(([id, label], index) => ({
      id,
      label,
      local: local[index] ?? null,
      server: current[index] ?? null,
    }));
  });
  protected readonly currentRevision = computed(() => {
    if (this.store.conflict.hasValue()) return String(this.store.conflict.value().version_no);
    const served = this.store.failure()?.details.find((detail) => detail.path === 'version');
    return served?.reason ?? null;
  });

  constructor() {
    // From the page, not the form: a narrow viewport removes the form while a create is in flight.
    effect(() => {
      const id = this.store.createdId();
      if (id) untracked(() => void this.openCreated(id));
    });
    afterRenderEffect(() => {
      if (this.narrow()) {
        const removed = this.lastFocused && !this.document.contains(this.lastFocused);
        if (removed || this.confirming() !== null) {
          this.confirming.set(null);
          this.readOnlyHeading()?.nativeElement.focus();
        }
      }
      this.lastFocused = this.host.nativeElement.contains(this.document.activeElement)
        ? this.document.activeElement
        : null;
    });
  }

  /** The route's deactivation question: unsaved text is never dropped without asking. */
  confirmLeave(): Promise<boolean> {
    // The conflict dialog already asks what to do with the draft.
    if (this.store.conflictOpen()) return this.keepScope().then(() => false);
    if (!this.store.dirty()) return Promise.resolve(true);
    // A second navigation while the question is open takes the same answer.
    return (this.leaving ??= this.askToLeave());
  }

  protected warnUnsaved(event: BeforeUnloadEvent): void {
    if (!this.store.dirty()) return;
    event.preventDefault();
    event.returnValue = '';
  }

  protected rememberFocus(event: FocusEvent): void {
    this.lastFocused = event.target instanceof Element ? event.target : null;
  }

  private async openCreated(id: string): Promise<void> {
    const scope = this.store.scope();
    if (!scope) return;
    await this.router.navigate(roleProfilesLink(scope, id), { state: { created: true } });
  }

  protected askRetirement(retired: boolean): void {
    if (!this.store.canWrite() || !this.store.viewport.allowsMutation()) return;
    if (this.store.saving() || this.store.outdated() || !this.store.retryWait.ready()) return;
    this.confirming.set(retired);
  }

  /** The dialog's own restore can land on the skip link once confirming starts a save. */
  protected focusRetireButton(): void {
    this.retireButton()?.nativeElement.focus();
  }

  protected async confirmRetirement(): Promise<void> {
    const retired = this.confirming();
    this.confirming.set(null);
    if (retired === null || !this.store.viewport.allowsMutation()) return;
    await this.store.setRetired(retired);
  }

  private async askToLeave(): Promise<boolean> {
    const ref = this.dialogs.open<boolean>(RequirementLeaveDialogComponent, {
      role: 'alertdialog',
      autoFocus: '[data-leave-cancel]',
      showCloseButton: false,
      size: 'md',
    });
    const discard = (await firstValueFrom(ref.closed$, { defaultValue: false })) === true;
    this.leaving = null;
    if (!discard) await this.keepScope();
    return discard;
  }

  /** The destination's guards have already moved the session; staying has to move it back. */
  private async keepScope(): Promise<void> {
    const opened = this.store.scope();
    if (opened && !this.store.here())
      await this.store.session.resolveScope(opened.org, opened.project);
  }

  private outcomeText(base: RoleProfile | undefined): string {
    const outcome = this.store.outcome();
    if (outcome === 'unchanged')
      return $localize`:@@authoring.role-profiles.unchanged:No changes; the current version is unchanged.`;
    // The history entry keeps the creation flag across a reload, by which time it may be stale.
    if (outcome === 'created')
      return base?.version_no === 1
        ? $localize`:@@authoring.role-profiles.created:Profile created as version ${base.version_no}:VERSION:.`
        : '';
    const version = this.store.savedVersion();
    if (!version) return '';
    switch (outcome) {
      case 'saved':
        return $localize`:@@authoring.role-profiles.saved:Saved as version ${version}:VERSION:.`;
      case 'retired':
        return $localize`:@@authoring.role-profiles.retired-outcome:Profile retired in version ${version}:VERSION:.`;
      case 'reactivated':
        return $localize`:@@authoring.role-profiles.reactivated-outcome:Profile reactivated in version ${version}:VERSION:.`;
      default:
        return '';
    }
  }
}
