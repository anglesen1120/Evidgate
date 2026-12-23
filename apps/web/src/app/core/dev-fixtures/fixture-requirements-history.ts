// The history read's review states: the generated version lists a static corpus cannot hold.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type { RequirementVersionDto } from '@evidgate/sdk';
import { newUuid } from '../http/random-id';
import type { FixtureEntry } from './fixture-catalog-entries';
import { findFixtureEntry } from './fixture-catalog';
import { queryParameter } from './fixture-routes';
import {
  SMALL_PAGE,
  answer,
  pageOf,
  unicodeBody,
  versionRow,
  type RequirementState,
} from './fixture-requirement-seed';

const OPERATION = 'listRequirementVersions';
const DEFAULT_PAGE = 50;
/** The newest version number of the endless history; only the client's retention cap ends it. */
const ENDLESS_NEWEST = 100_000;

/** `firstRead` is true once per session, so a later refresh can fail while the rows stay. */
export function requirementHistory(
  request: HttpRequest<unknown>,
  state: RequirementState | undefined,
  variant: string,
  firstRead: () => boolean,
): FixtureEntry | undefined {
  const limit = Number(queryParameter(request.urlWithParams, 'limit') ?? '') || DEFAULT_PAGE;
  const cursor = queryParameter(request.urlWithParams, 'cursor');
  const page = (rows: RequirementVersionDto[], size = limit) =>
    answer(
      OPERATION,
      pageOf(rows, (row) => row.version_id, size, cursor),
    );
  const stored = () => (state ? page(state.versions) : findFixtureEntry(OPERATION, 'not-found'));
  switch (variant) {
    case 'ok':
      return stored();
    case 'empty':
      return answer(OPERATION, { items: [], next_cursor: null });
    case 'refresh-error-retained':
      return firstRead() ? stored() : findFixtureEntry(OPERATION, 'error');
    case 'retention-cap':
      return answer(OPERATION, endlessPage(limit, cursor));
    case 'three-versions-restored-v1':
      return page(restoredHistory());
    case 'source-author-reason':
      return page(attributedHistory(true));
    case 'null-author-reason':
      return page(attributedHistory(false));
    case 'byte-limited-page':
      return page(bulkyHistory(), SMALL_PAGE);
    case 'history-page-2':
      return page(plainHistory(), SMALL_PAGE);
    case 'partial-error':
      return cursor === null
        ? page(plainHistory(), SMALL_PAGE)
        : findFixtureEntry(OPERATION, 'error');
    default:
      return findFixtureEntry(OPERATION, variant);
  }
}

/** Every page has fresh rows and a cursor. */
function endlessPage(limit: number, cursor: string | null) {
  const offset = cursor !== null && cursor.startsWith('n:') ? Number(cursor.slice(2)) || 0 : 0;
  return {
    items: Array.from({ length: limit }, (_, index) => {
      const no = ENDLESS_NEWEST - offset - index;
      return versionRow(9, no, 'Revision ' + no + '.');
    }),
    next_cursor: 'n:' + (offset + limit),
  };
}

function restoredHistory(): RequirementVersionDto[] {
  const first = 'Draft one.';
  const restored = versionRow(9, 3, first, {
    reason: 'Back to the agreed wording.',
    author_membership_id: newUuid(),
  });
  return [restored, versionRow(9, 2, 'Draft two, reworded.'), versionRow(9, 1, first)];
}

function attributedHistory(attributed: boolean): RequirementVersionDto[] {
  const sources = ['ai', 'tracker', 'import', 'manual'] as const;
  return sources.map((source, index) =>
    versionRow(9, sources.length - index, 'Body from ' + source + '.', {
      source,
      author_membership_id: attributed ? newUuid() : null,
      reason: attributed ? 'Change via ' + source : null,
    }),
  );
}

function bulkyHistory(): RequirementVersionDto[] {
  return [5, 4, 3, 2, 1].map((no) => versionRow(9, no, unicodeBody() + ' #' + no));
}

function plainHistory(): RequirementVersionDto[] {
  return [5, 4, 3, 2, 1].map((no) => versionRow(9, no, 'Revision ' + no + '.'));
}
