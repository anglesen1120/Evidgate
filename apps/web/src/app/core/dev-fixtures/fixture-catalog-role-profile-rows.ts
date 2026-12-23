// The role profile corpus rows. The dev backend answers `ok` from the stateful scenario; these
// hold its starting state and every refusal a toggle can ask for.
import d0 from '../../../../../../fixtures/web-api/role-profiles-list/input.json';
import d1 from '../../../../../../fixtures/web-api/role-profiles-list-empty/input.json';
import d2 from '../../../../../../fixtures/web-api/role-profiles-list-forbidden/input.json';
import d3 from '../../../../../../fixtures/web-api/role-profiles-list-unavailable/input.json';
import d4 from '../../../../../../fixtures/web-api/role-profile-head/input.json';
import d5 from '../../../../../../fixtures/web-api/role-profile-version-1/input.json';
import d6 from '../../../../../../fixtures/web-api/role-profile-retired/input.json';
import d7 from '../../../../../../fixtures/web-api/role-profile-checklist-only/input.json';
import d8 from '../../../../../../fixtures/web-api/role-profile-not-found/input.json';
import d9 from '../../../../../../fixtures/web-api/role-profile-versions/input.json';
import d10 from '../../../../../../fixtures/web-api/role-profile-create/input.json';
import d11 from '../../../../../../fixtures/web-api/role-profile-create-quota/input.json';
import d12 from '../../../../../../fixtures/web-api/role-profile-create-secret/input.json';
import d13 from '../../../../../../fixtures/web-api/role-profile-save/input.json';
import d14 from '../../../../../../fixtures/web-api/role-profile-save-conflict/input.json';
import d15 from '../../../../../../fixtures/web-api/role-profile-save-secret/input.json';
import d16 from '../../../../../../fixtures/web-api/role-profile-save-unavailable/input.json';
import d17 from '../../../../../../fixtures/web-api/role-profile-forbidden/input.json';
import d18 from '../../../../../../fixtures/web-api/role-profile-unavailable/input.json';
import d19 from '../../../../../../fixtures/web-api/role-profile-versions-unavailable/input.json';
import type { FixtureCatalogRow } from './fixture-document';

export const FIXTURE_CATALOG_ROLE_PROFILE_ROWS: readonly FixtureCatalogRow[] = [
  { name: 'role-profiles-list', document: d0 },
  { name: 'role-profiles-list-empty', document: d1 },
  { name: 'role-profiles-list-forbidden', document: d2 },
  { name: 'role-profiles-list-unavailable', document: d3 },
  { name: 'role-profile-head', document: d4 },
  { name: 'role-profile-version-1', document: d5 },
  { name: 'role-profile-retired', document: d6 },
  { name: 'role-profile-checklist-only', document: d7 },
  { name: 'role-profile-not-found', document: d8 },
  { name: 'role-profile-versions', document: d9 },
  { name: 'role-profile-create', document: d10 },
  { name: 'role-profile-create-quota', document: d11 },
  { name: 'role-profile-create-secret', document: d12 },
  { name: 'role-profile-save', document: d13 },
  { name: 'role-profile-save-conflict', document: d14 },
  { name: 'role-profile-save-secret', document: d15 },
  { name: 'role-profile-save-unavailable', document: d16 },
  { name: 'role-profile-forbidden', document: d17 },
  { name: 'role-profile-unavailable', document: d18 },
  { name: 'role-profile-versions-unavailable', document: d19 },
];
