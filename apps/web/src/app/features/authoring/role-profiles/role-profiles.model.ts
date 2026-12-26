import type { RoleProfileDocument } from '@evidgate/sdk';

import schema from '../../../../../../../contracts/schemas/role-profile.v1.json';
import { count, normalized } from '../ai-settings/ai-settings.model';

export type OutputKind = RoleProfileDocument['allowed_output_kinds'][number];
export type ProfileLanguage = RoleProfileDocument['language'];
export type ProfileTextField = 'name' | 'description' | 'style_instructions' | 'reason';
export type ProfileField = ProfileTextField | 'language' | 'allowed_output_kinds';

/** Every kind a profile may hold, so a draft never drops a stored one; the build offers fewer. */
export const OUTPUT_KINDS: readonly OutputKind[] = [
  'checklist',
  'test_case',
  'release_summary',
  'failure_triage',
];
export const LANGUAGES: readonly ProfileLanguage[] = ['vi', 'en'];
export const ROLE_PROFILE_PAGE_SIZE = 20;

export const TEXT_LIMITS: Readonly<Record<ProfileTextField, number>> = {
  name: schema.properties.name.maxLength,
  description: schema.properties.description.maxLength,
  style_instructions: schema.properties.style_instructions.maxLength,
  reason: 500,
};

export const FIELD_LABELS: Readonly<Record<ProfileField, string>> = {
  name: $localize`:@@authoring.role-profiles.field-name:Name`,
  description: $localize`:@@authoring.role-profiles.field-description:Description`,
  language: $localize`:@@authoring.role-profiles.field-language:Language`,
  allowed_output_kinds: $localize`:@@authoring.role-profiles.field-kinds:Allowed output types`,
  style_instructions: $localize`:@@authoring.role-profiles.field-instructions:Style and priority instructions`,
  reason: $localize`:@@authoring.role-profiles.field-reason:Save reason`,
};

const KIND_LABELS: Readonly<Record<OutputKind, string>> = {
  checklist: $localize`:@@authoring.role-profiles.kind-checklist:Checklist`,
  test_case: $localize`:@@authoring.role-profiles.kind-test-case:Test case`,
  release_summary: $localize`:@@authoring.role-profiles.kind-release-summary:Release summary`,
  failure_triage: $localize`:@@authoring.role-profiles.kind-failure-triage:Failure triage`,
};

/** Endonyms, so they read the same in every locale. */
const LANGUAGE_NAMES: Readonly<Record<ProfileLanguage, string>> = {
  vi: 'Tiếng Việt',
  en: 'English',
};

export function kindLabel(kind: OutputKind): string {
  return KIND_LABELS[kind];
}

export function kindsLabel(kinds: readonly OutputKind[]): string {
  return kinds.map(kindLabel).join(', ');
}

export function languageLabel(language: ProfileLanguage): string {
  return LANGUAGE_NAMES[language];
}

/** The language stays empty until a new profile chooses one; the screen never picks it. */
export type ProfileDraft = Readonly<
  Pick<RoleProfileDocument, 'name' | 'description' | 'style_instructions'> &
    Record<'language', ProfileLanguage | ''> &
    Record<'allowed_output_kinds', readonly OutputKind[]>
>;

export const EMPTY_DRAFT: ProfileDraft = {
  name: '',
  description: '',
  language: '',
  style_instructions: '',
  allowed_output_kinds: [],
};

export function draftOf(content: RoleProfileDocument): ProfileDraft {
  return {
    name: content.name,
    description: content.description,
    language: content.language,
    style_instructions: content.style_instructions,
    allowed_output_kinds: OUTPUT_KINDS.filter((kind) =>
      content.allowed_output_kinds.includes(kind),
    ),
  };
}

export function sameDraft(left: ProfileDraft, right: ProfileDraft): boolean {
  return (
    left.name === right.name &&
    left.description === right.description &&
    left.language === right.language &&
    left.style_instructions === right.style_instructions &&
    left.allowed_output_kinds.join() === right.allowed_output_kinds.join()
  );
}

/** The document to send, or `null` while no language has been chosen. */
export function contentOf(draft: ProfileDraft): RoleProfileDocument | null {
  if (draft.language === '') return null;
  return {
    name: normalized(draft.name),
    description: normalized(draft.description),
    language: draft.language,
    style_instructions: normalized(draft.style_instructions),
    allowed_output_kinds: OUTPUT_KINDS.filter((kind) => draft.allowed_output_kinds.includes(kind)),
  };
}

export type LocalProblem = 'required' | 'too_long';

/** What the client can refuse before sending; secrets and hidden characters are the server's. */
export function localProblem(
  field: ProfileField,
  draft: ProfileDraft,
  reason: string,
): LocalProblem | null {
  if (field === 'language') return draft.language === '' ? 'required' : null;
  if (field === 'allowed_output_kinds') {
    return draft.allowed_output_kinds.length === 0 ? 'required' : null;
  }
  const value = field === 'reason' ? reason : draft[field];
  if (field === 'name' && normalized(value) === '') return 'required';
  return count(value) > TEXT_LIMITS[field] ? 'too_long' : null;
}

const CONTENT_FIELDS: readonly ProfileField[] = [
  'name',
  'description',
  'language',
  'style_instructions',
  'allowed_output_kinds',
];

/** The form field a served error path names; `null` for a refusal of the request as a whole. */
export function fieldOfPath(path: string): ProfileField | null {
  if (path === '/reason') return 'reason';
  return CONTENT_FIELDS.find((field) => path === `/content/${field}`) ?? null;
}

/** A column minimum of `characters`; without one the name column squeezes the others to a letter. */
export function readable(characters: number): { min: string } {
  return { min: `calc(${characters}ch + var(--eg-space-4) * 2)` };
}
