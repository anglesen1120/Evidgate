import { NgTemplateOutlet } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  LOCALE_ID,
  signal,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { HlmButton } from '@evidgate/ui/button';
import { HlmCard, HlmCardContent } from '@evidgate/ui/card';
import { HlmCheckbox } from '@evidgate/ui/checkbox';
import { HlmInput } from '@evidgate/ui/input';
import { HlmLabel } from '@evidgate/ui/label';
import { HlmSelectImports } from '@evidgate/ui/select';

import { isAiKindOffered } from '../../../shared/ai/run-result-kinds';
import { FieldFeedbackComponent } from '../../../shared/forms/field-feedback.component';
import { createFormFeedback } from '../../../shared/forms/form-feedback';
import { FormErrorSummaryComponent } from '../../../shared/forms/form-error-summary.component';
import {
  FieldRequirementComponent,
  FormRequiredNoteComponent,
} from '../../../shared/forms/form-requirement.component';
import { RequestStateComponent } from '../../../shared/ui/states/request-state.component';
import { ENTRY_ACTIVE } from '../../../shell/nav/entry-active';
import { count } from '../ai-settings/ai-settings.model';
import { RoleProfileEditorStore } from './role-profile-editor.store';
import { RoleProfileScopeNoticeComponent } from './role-profile-scope-notice.component';
import { copyLocale, reasonMessage } from './role-profiles.copy';
import {
  FIELD_LABELS,
  fieldOfPath,
  kindLabel,
  LANGUAGES,
  languageLabel,
  localProblem,
  OUTPUT_KINDS,
  TEXT_LIMITS,
  type OutputKind,
  type ProfileField,
  type ProfileLanguage,
  type ProfileTextField,
} from './role-profiles.model';

const FIELD_IDS: Readonly<Record<ProfileField, string>> = {
  name: 'role-name',
  description: 'role-description',
  language: 'role-language',
  allowed_output_kinds: 'role-kinds',
  style_instructions: 'role-instructions',
  reason: 'role-reason',
};

/** Form order, which is also the order of the error summary. */
const FIELD_ORDER: readonly ProfileField[] = [
  'name',
  'description',
  'language',
  'allowed_output_kinds',
  'style_instructions',
  'reason',
];

const COUNTED: readonly ProfileTextField[] = [
  'name',
  'description',
  'style_instructions',
  'reason',
];

@Component({
  selector: 'app-role-profile-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    FieldFeedbackComponent,
    FieldRequirementComponent,
    FormErrorSummaryComponent,
    FormRequiredNoteComponent,
    FormsModule,
    HlmButton,
    HlmCard,
    HlmCardContent,
    HlmCheckbox,
    HlmInput,
    HlmLabel,
    HlmSelectImports,
    NgTemplateOutlet,
    RequestStateComponent,
    RoleProfileScopeNoticeComponent,
  ],
  host: { class: 'block min-w-0' },
  templateUrl: './role-profile-form.component.html',
})
export class RoleProfileFormComponent {
  protected readonly store = inject(RoleProfileEditorStore);
  private readonly locale = copyLocale(inject(LOCALE_ID));
  private destroyed = false;
  protected readonly languages = LANGUAGES;
  private readonly entryActive = inject(ENTRY_ACTIVE);
  protected readonly closedKinds: ReadonlySet<OutputKind> = new Set(
    OUTPUT_KINDS.filter((kind) => !isAiKindOffered(kind, this.entryActive)),
  );
  /** A closed kind is listed, locked, only while the profile already allows it. */
  protected readonly kinds = computed(() => {
    const allowed = this.store.draft().allowed_output_kinds;
    return OUTPUT_KINDS.filter((kind) => !this.closedKinds.has(kind) || allowed.includes(kind));
  });
  protected readonly kindLabel = kindLabel;
  protected readonly languageLabel = languageLabel;
  protected readonly labels = FIELD_LABELS;
  protected readonly limits = TEXT_LIMITS;
  protected readonly count = count;
  protected readonly announcement = signal('');
  private readonly composing = signal<ReadonlySet<ProfileTextField>>(new Set());
  private readonly bandsAtCompositionStart = new Map<ProfileTextField, number>();
  protected readonly locked = computed(
    () => !this.store.canWrite() || this.store.saving() || this.store.outdated(),
  );
  protected readonly retiring = computed(() => this.store.base()?.retired === true);
  protected readonly isNew = computed(() => this.store.profileId() === '');

  protected readonly feedback = createFormFeedback(
    FIELD_ORDER.map((field) => ({
      id: FIELD_IDS[field],
      label: FIELD_LABELS[field],
      describedBy: COUNTED.some((counted) => counted === field)
        ? `${FIELD_IDS[field]}-counter`
        : null,
      error: () => this.fieldError(field),
    })),
  );
  protected readonly entries = Object.fromEntries(
    FIELD_ORDER.map((field, index) => [field, this.feedback.fields[index]]),
  );

  /** A refusal that names no field: quota, idempotency, lock contention, transport. */
  protected readonly formProblem = computed(() => {
    const failure = this.store.failure();
    if (failure?.kind !== 'validation') return null;
    if (failure.details.some((detail) => fieldOfPath(detail.path ?? '') !== null)) return null;
    return reasonMessage(failure.details[0]?.reason ?? '', this.locale);
  });
  protected readonly requestFailure = computed(() => {
    const failure = this.store.failure();
    return failure && failure.kind !== 'validation' && failure.kind !== 'precondition_failed'
      ? failure
      : null;
  });

  constructor() {
    inject(DestroyRef).onDestroy(() => (this.destroyed = true));
  }

  protected editText(field: ProfileTextField, value: string): void {
    const before = this.band(field, this.value(field));
    if (field === 'reason') this.store.editReason(value);
    else this.store.edit({ [field]: value });
    const after = this.band(field, value);
    if (!this.composing().has(field) && before !== after) this.announceBoundary(after);
  }

  protected compose(field: ProfileTextField, active: boolean): void {
    const fields = new Set(this.composing());
    const band = this.band(field, this.value(field));
    if (active) {
      this.bandsAtCompositionStart.set(field, band);
      fields.add(field);
    } else {
      fields.delete(field);
      if (this.bandsAtCompositionStart.get(field) !== band) this.announceBoundary(band);
      this.bandsAtCompositionStart.delete(field);
    }
    this.composing.set(fields);
  }

  protected chooseLanguage(language: ProfileLanguage | null | undefined): void {
    if (language && !this.locked()) this.store.edit({ language });
  }

  protected chooseKind(kind: OutputKind, checked: boolean): void {
    const current = this.store.draft().allowed_output_kinds;
    this.store.edit({
      allowed_output_kinds: OUTPUT_KINDS.filter((value) =>
        value === kind ? checked : current.includes(value),
      ),
    });
    this.entries['allowed_output_kinds']?.blur();
  }

  protected value(field: ProfileTextField): string {
    return field === 'reason' ? this.store.reason() : this.store.draft()[field];
  }

  protected async save(): Promise<void> {
    if (this.locked() || !this.store.viewport.allowsMutation() || this.composing().size > 0) return;
    if (!this.feedback.submit()) return;
    await this.store.save();
    if (!this.destroyed && this.store.failure()?.kind === 'validation') this.feedback.submit();
  }

  private fieldError(field: ProfileField): string | null {
    if (COUNTED.some((counted) => counted === field && this.composing().has(counted))) return null;
    const problem = localProblem(field, this.store.draft(), this.store.reason());
    if (problem) return reasonMessage(problem, this.locale);
    const failure = this.store.failure();
    if (failure?.kind !== 'validation') return null;
    const refused = failure.details.find((detail) => fieldOfPath(detail.path ?? '') === field);
    return refused ? reasonMessage(refused.reason ?? '', this.locale) : null;
  }

  /** -1 within, 0 at, 1 past the limit: only a change of side is announced. */
  private band(field: ProfileTextField, value: string): number {
    return Math.sign(count(value) - TEXT_LIMITS[field]);
  }

  private announceBoundary(band: number): void {
    this.announcement.set(
      band > 0
        ? $localize`:@@authoring.role-profiles.over-announcement:Character limit exceeded. Shorten the field before saving.`
        : band === 0
          ? $localize`:@@authoring.role-profiles.at-announcement:Character limit reached.`
          : $localize`:@@authoring.role-profiles.within-announcement:Within the character limit.`,
    );
  }
}
