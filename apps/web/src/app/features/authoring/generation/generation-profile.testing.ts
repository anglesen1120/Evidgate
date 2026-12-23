// Role profile rows and a catalogue stub shared by the generation specs. Spec-only.
import type { RoleProfileSummary, RolePromptTemplate } from '@evidgate/sdk';
import { vi, type Mock } from 'vitest';

import type { RoleProfilesDataService } from '../../../core/data/role-profiles-data.service';
import { profileOptions, type ProfileCatalogue, type ProfileChoice } from './generation-profile';

export function customProfile(overrides: Partial<RoleProfileSummary> = {}): RoleProfileSummary {
  return {
    id: 'profile-1',
    version_no: 2,
    content_hash: 'h-profile',
    retired: false,
    name: 'Web QA',
    description: 'Synthetic profile',
    language: 'en',
    allowed_output_kinds: ['checklist'],
    seed: null,
    created_at: '2026-12-23T00:00:00Z',
    updated_at: '2026-12-23T00:00:00Z',
    ...overrides,
  };
}

export function seedTemplate(overrides: Partial<RolePromptTemplate> = {}): RolePromptTemplate {
  return {
    id: 'tpl-1',
    seed_code: 'qa',
    seed_version: 3,
    output_kind: 'checklist',
    locale: 'vi',
    profile_defaults: {
      name: 'QA engineer',
      description: 'Synthetic seed',
      language: 'vi',
      style_instructions: 'Synthetic style',
      allowed_output_kinds: ['checklist'],
    },
    content_hash: 'h-seed',
    provenance: 'platform',
    ...overrides,
  };
}

export function catalogueOf(
  custom: readonly RoleProfileSummary[],
  seeds: readonly RolePromptTemplate[] = [],
): ProfileCatalogue {
  return {
    custom: { items: [...custom], complete: true },
    seeds: { items: [...seeds], complete: true },
  };
}

/** The choice the selector would make for one listed custom profile. */
export function choiceOf(row: RoleProfileSummary = customProfile()): ProfileChoice {
  return profileOptions(catalogueOf([row]), row.allowed_output_kinds[0] ?? 'checklist')[0]!.choice;
}

export interface RoleProfilesStub {
  readonly listAll: Mock<RoleProfilesDataService['listAll']>;
  readonly seeds: Mock<RoleProfilesDataService['seeds']>;
}

export function roleProfilesStub(
  custom: readonly RoleProfileSummary[] = [],
  seeds: readonly RolePromptTemplate[] = [],
): RoleProfilesStub {
  return {
    listAll: vi.fn<RoleProfilesDataService['listAll']>(() =>
      Promise.resolve({ items: [...custom], complete: true }),
    ),
    seeds: vi.fn<RoleProfilesDataService['seeds']>(() =>
      Promise.resolve({ items: [...seeds], complete: true }),
    ),
  };
}
