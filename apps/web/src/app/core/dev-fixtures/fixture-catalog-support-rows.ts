import list from '../../../../../../fixtures/web-api/support-grants-list/input.json';
import second from '../../../../../../fixtures/web-api/support-grants-list-page-2/input.json';
import empty from '../../../../../../fixtures/web-api/support-grants-list-empty/input.json';
import forbidden from '../../../../../../fixtures/web-api/support-grants-list-forbidden/input.json';
import unavailable from '../../../../../../fixtures/web-api/support-grants-list-unavailable/input.json';
import approve from '../../../../../../fixtures/web-api/support-grant-approve/input.json';
import notAdmin from '../../../../../../fixtures/web-api/support-grant-approve-not-admin/input.json';
import notRequested from '../../../../../../fixtures/web-api/support-grant-approve-not-requested/input.json';
import mustDiffer from '../../../../../../fixtures/web-api/support-grant-approve-must-differ/input.json';
import idempotency from '../../../../../../fixtures/web-api/support-grant-approve-idempotency/input.json';
import precondition from '../../../../../../fixtures/web-api/support-grant-approve-precondition/input.json';
import approveDown from '../../../../../../fixtures/web-api/support-grant-approve-unavailable/input.json';
import revoke from '../../../../../../fixtures/web-api/support-grant-revoke/input.json';
import alreadyRevoked from '../../../../../../fixtures/web-api/support-grant-revoke-already/input.json';
import type { FixtureCatalogRow } from './fixture-document';

export const FIXTURE_CATALOG_SUPPORT_ROWS: readonly FixtureCatalogRow[] = [
  { name: 'support-grants-list', document: list },
  { name: 'support-grants-list-page-2', document: second, cursor: 'support-grants-next' },
  { name: 'support-grants-list-empty', document: empty },
  { name: 'support-grants-list-forbidden', document: forbidden },
  { name: 'support-grants-list-unavailable', document: unavailable },
  { name: 'support-grant-approve', document: approve },
  { name: 'support-grant-approve-not-admin', document: notAdmin },
  { name: 'support-grant-approve-not-requested', document: notRequested },
  { name: 'support-grant-approve-must-differ', document: mustDiffer },
  { name: 'support-grant-approve-idempotency', document: idempotency },
  { name: 'support-grant-approve-precondition', document: precondition },
  { name: 'support-grant-approve-unavailable', document: approveDown },
  { name: 'support-grant-revoke', document: revoke },
  { name: 'support-grant-revoke-already', document: alreadyRevoked },
];
