// The role profile a run names: the choice, its labels, the choices a catalogue offers for one
// output kind, and why a chosen one can no longer be used. Nothing here picks a substitute.
import type {
  GenerationRoleProfileRef,
  RoleProfileSummary,
  RolePromptTemplate,
} from '@evidgate/sdk';

import type { BoundedRead } from '../../../core/data/role-profiles-data.service';
import type { OutputKind } from './generation-models';

export const RUN_NOTE_LIMIT = 500;

type ProfileKind = RoleProfileSummary['allowed_output_kinds'][number];

export interface ProfileChoice {
  /** Sent exactly as shown: identity, pinned version and source. */
  readonly ref: Required<GenerationRoleProfileRef>;
  readonly name: string;
  readonly language: 'vi' | 'en';
  /** The output kinds the pinned version allows, whether or not this flow can make them. */
  readonly kinds: readonly ProfileKind[];
}

export interface ProfileCatalogue {
  readonly custom: BoundedRead<RoleProfileSummary>;
  readonly seeds: BoundedRead<RolePromptTemplate>;
}

export interface ProfileOption {
  readonly key: string;
  readonly choice: ProfileChoice;
  readonly retired: boolean;
}

/** Why the chosen profile cannot be used; `null` when nothing says it cannot. */
export type ProfileIssue = 'wrong_kind' | 'retired' | 'gone';

export const DEFAULT_PROFILE_KEY = 'default';

export const DEFAULT_PROFILE_LABEL = $localize`:@@authoring.generation.profile-default:Platform default prompt (no role profile)`;

const SOURCE_LABELS: Readonly<Record<string, string>> = {
  custom: $localize`:@@authoring.generation.profile-source-custom:Custom profile`,
  seed: $localize`:@@authoring.generation.profile-source-seed:Platform seed`,
  platform_default: DEFAULT_PROFILE_LABEL,
  none: $localize`:@@authoring.generation.profile-source-none:No role profile (translation)`,
};

/** Endonyms, so they are the same in every locale. */
const LANGUAGE_NAMES = { vi: 'Tiếng Việt', en: 'English' } as const;

/** The localized name of a pin's source; an unknown token is shown as served. */
export function profileSourceLabel(source: string): string {
  return SOURCE_LABELS[source] ?? source;
}

export function profileKey(ref: ProfileChoice['ref']): string {
  return `${ref.source}:${ref.profile_id}:${ref.version_no}`;
}

/** Name, explicit version and source; a seed also says which language it writes. */
export function profileLabel(choice: ProfileChoice): string {
  const { source, version_no } = choice.ref;
  const parts = [choice.name, `v${version_no}`, profileSourceLabel(source)];
  if (source === 'seed') parts.push(LANGUAGE_NAMES[choice.language]);
  return parts.join(' · ');
}

function customOption(row: RoleProfileSummary): ProfileOption {
  return {
    key: profileKey({ profile_id: row.id, version_no: row.version_no, source: 'custom' }),
    choice: {
      ref: { profile_id: row.id, version_no: row.version_no, source: 'custom' },
      name: row.name,
      language: row.language,
      kinds: row.allowed_output_kinds,
    },
    retired: row.retired,
  };
}

function seedOption(row: RolePromptTemplate): ProfileOption {
  return {
    key: profileKey({ profile_id: row.id, version_no: row.seed_version, source: 'seed' }),
    choice: {
      ref: { profile_id: row.id, version_no: row.seed_version, source: 'seed' },
      name: row.profile_defaults.name,
      language: row.locale,
      kinds: [row.output_kind],
    },
    retired: false,
  };
}

/** Custom profiles, then platform seeds, that allow `kind`. Retired ones stay, marked. */
export function profileOptions(
  catalogue: ProfileCatalogue,
  kind: ProfileKind,
): readonly ProfileOption[] {
  return [
    ...catalogue.custom.items.map(customOption),
    ...catalogue.seeds.items.map(seedOption),
  ].filter((option) => option.choice.kinds.includes(kind));
}

/**
 * A custom profile is gone or retired by its current head; a newer head alone leaves the pinned
 * version usable. An unread or cut-off catalogue proves nothing, so the server decides then.
 */
export function profileIssue(
  choice: ProfileChoice | null,
  kind: OutputKind,
  catalogue: ProfileCatalogue | null,
): ProfileIssue | null {
  if (choice === null) return null;
  if (!choice.kinds.includes(kind)) return 'wrong_kind';
  if (catalogue === null) return null;
  const { profile_id, source } = choice.ref;
  if (source === 'seed') {
    const listed = catalogue.seeds.items.some((row) => row.id === profile_id);
    return !listed && catalogue.seeds.complete ? 'gone' : null;
  }
  const head = catalogue.custom.items.find((row) => row.id === profile_id);
  if (head === undefined) return catalogue.custom.complete ? 'gone' : null;
  return head.retired ? 'retired' : null;
}

/** The head version of a chosen custom profile when it moved past the pinned one. */
export function newerVersion(
  choice: ProfileChoice | null,
  catalogue: ProfileCatalogue | null,
): number | null {
  if (choice === null || choice.ref.source !== 'custom' || catalogue === null) return null;
  const head = catalogue.custom.items.find((row) => row.id === choice.ref.profile_id);
  return head !== undefined && head.version_no > choice.ref.version_no ? head.version_no : null;
}
