// The requirement workspace's review states: list, read, create, edit, remove, history and restore.
// The corpus rows hold every refusal; this scenario holds what a static document cannot: a save
// that bumps the identity `version` and appends one stored version (every edit does), a
// stale tag answered 412 while the head stays readable, and a restore that appends one more
// version equal to the one restored.
//
// The state is per project and seeded on first use (`fixture-requirement-seed.ts`). A
// `?fixture.variant.<operationId>=<variant>` toggle always wins: a name the corpus holds answers
// that refusal, and the generated states below (`empty`, `page-2`, `retention-cap`, ...) are
// built here from the seed so they cannot drift from it.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type {
  RequirementDetailDto,
  RequirementVersionDto,
  RequirementWriteResponse,
} from '@evidgate/sdk';
import { newUuid } from '../http/random-id';
import type { FixtureEntry } from './fixture-catalog-entries';
import { findFixtureEntry } from './fixture-catalog';
import { queryParameter } from './fixture-routes';
import {
  HTML_LOOKING_BODY,
  HTML_LOOKING_TITLE,
  LONG_VI_TITLE,
  answer,
  bodyDigest,
  generatedRows,
  listItem,
  pageOf,
  requirementEtag,
  seedInstant,
  seedRequirements,
  unicodeBody,
  versionRow,
  type RequirementState,
} from './fixture-requirement-seed';

type VariantFor = (operation: string) => string;

const ROUTE =
  /^\/projects\/([^/]+)\/authoring\/requirements(?:\/([^/]+))?(?:\/(versions|restore))?$/;
const DEFAULT_LIST_PAGE = 20;
const DEFAULT_HISTORY_PAGE = 50;
/** Pages of the "refused to finish" history: small enough to need a second request. */
const SMALL_PAGE = 2;
const KINDS = ['user_story', 'acceptance_criterion', 'epic', 'spec_section', 'other'] as const;

export function objectBody(request: HttpRequest<unknown>): Record<string, unknown> {
  const raw: unknown = request.body;
  const parsed: unknown = typeof raw === 'string' ? safeParse(raw) : raw;
  return typeof parsed === 'object' && parsed !== null && !Array.isArray(parsed)
    ? Object.fromEntries(Object.entries(parsed))
    : {};
}

function safeParse(text: string): unknown {
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
}

function textOf(value: unknown): string | undefined {
  return typeof value === 'string' ? value : undefined;
}

function nullableText(value: unknown): string | null | undefined {
  return value === null ? null : textOf(value);
}

function kindOf(value: unknown): RequirementDetailDto['kind'] | undefined {
  return KINDS.find((kind) => kind === value);
}

export class RequirementsFixtureScenario {
  private readonly projects = new Map<string, Map<string, RequirementState>>();
  private appended = 0;
  private refreshReads = 0;

  /** The stored head of a requirement, for the coverage scenario's pin. */
  head(project: string, id: string): RequirementDetailDto | undefined {
    return this.requirements(project).get(id)?.head;
  }

  entry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const match = ROUTE.exec(path);
    const project = match?.[1];
    if (project === undefined) return undefined;
    const id = match?.[2];
    const tail = match?.[3];
    if (id === undefined) {
      if (request.method === 'GET') return this.list(request, project, variantFor);
      return request.method === 'POST' ? this.create(request, project, variantFor) : undefined;
    }
    if (tail === 'versions') {
      return request.method === 'GET' ? this.versions(request, project, id, variantFor) : undefined;
    }
    if (tail === 'restore') {
      return request.method === 'POST' ? this.restore(request, project, id, variantFor) : undefined;
    }
    if (request.method === 'GET') return this.read(project, id, variantFor);
    if (request.method === 'PATCH') return this.update(request, project, id, variantFor);
    return request.method === 'DELETE' ? this.remove(request, project, id, variantFor) : undefined;
  }

  private list(
    request: HttpRequest<unknown>,
    project: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const variant = variantFor('listRequirements');
    const limit = Number(queryParameter(request.urlWithParams, 'limit') ?? '') || DEFAULT_LIST_PAGE;
    const cursor = queryParameter(request.urlWithParams, 'cursor');
    const live = [...this.requirements(project).values()]
      .map((state) => state.head)
      .filter((head) => head.deleted_at === null);
    const rows = live.map(listItem);
    const first = (items: typeof rows) => pageOf(items, (row) => row.requirement_id, limit, cursor);
    switch (variant) {
      case 'ok':
      case 'ok-hierarchy':
        return answer('listRequirements', first(rows));
      case 'loading':
        return answer('listRequirements', first(rows), { latency: 60_000 });
      case 'empty':
        return answer('listRequirements', { items: [], next_cursor: null });
      case 'same-title-different-ids':
        return answer('listRequirements', {
          items: rows.slice(0, 3).map((row) => ({ ...row, title: 'Pay by card' })),
          next_cursor: null,
        });
      case 'parent-outside-window':
        return answer('listRequirements', {
          items: rows.filter((row) => row.parent_requirement_id !== null).slice(0, 3),
          next_cursor: null,
        });
      case 'page-2':
        return answer(
          'listRequirements',
          pageOf(rows, (row) => row.requirement_id, SMALL_PAGE + 1, cursor),
        );
      case 'retention-cap':
        return answer('listRequirements', this.endlessPage(limit, cursor));
      case 'long-vi':
        return answer('listRequirements', {
          items: rows.map((row) => ({ ...row, title: LONG_VI_TITLE })),
          next_cursor: null,
        });
      case 'refresh-error-retained':
        return this.refreshReads++ === 0
          ? answer('listRequirements', first(rows))
          : findFixtureEntry('listRequirements', 'error');
      default:
        return findFixtureEntry('listRequirements', variant);
    }
  }

  /** Every page has fresh rows and a cursor, so only the client's retention cap ends the walk. */
  private endlessPage(limit: number, cursor: string | null) {
    const offset = cursor !== null && cursor.startsWith('n:') ? Number(cursor.slice(2)) || 0 : 0;
    return {
      items: generatedRows(offset, limit),
      next_cursor: 'n:' + (offset + limit),
    };
  }

  private read(project: string, id: string, variantFor: VariantFor): FixtureEntry | undefined {
    const variant = variantFor('getRequirement');
    const state = this.requirements(project).get(id);
    const base = state?.head ?? this.requirements(project).values().next().value?.head;
    switch (variant) {
      case 'ok':
      case 'read-only':
        return state
          ? answer('getRequirement', state.head, { etag: requirementEtag(state.head.version) })
          : findFixtureEntry('getRequirement', 'not-found');
      case 'loading':
        return state
          ? answer('getRequirement', state.head, {
              etag: requirementEtag(state.head.version),
              latency: 60_000,
            })
          : findFixtureEntry('getRequirement', 'not-found');
      case 'removed':
        return base ? this.shown(base, { deleted_at: seedInstant(900) }) : undefined;
      case 'html-looking-text':
        return base
          ? this.shown(base, { title: HTML_LOOKING_TITLE, body: HTML_LOOKING_BODY })
          : undefined;
      case '20k-unicode':
        return base ? this.shown(base, { body: unicodeBody() }) : undefined;
      default:
        return findFixtureEntry('getRequirement', variant);
    }
  }

  private shown(base: RequirementDetailDto, changes: Partial<RequirementDetailDto>): FixtureEntry {
    const head = { ...base, ...changes };
    return answer('getRequirement', head, { etag: requirementEtag(head.version) });
  }

  private create(
    request: HttpRequest<unknown>,
    project: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const variant = variantFor('createRequirement');
    if (variant !== 'ok') return findFixtureEntry('createRequirement', variant);
    const body = objectBody(request);
    const title = textOf(body['title'])?.trim() ?? '';
    const kind = kindOf(body['kind']);
    if (title === '' || kind === undefined) {
      return findFixtureEntry('createRequirement', 'validation-title');
    }
    const text = textOf(body['body']) ?? '';
    const id = newUuid();
    const version = versionRow(9, 1, text, {
      version_id: newUuid(),
      reason: nullableText(body['reason']) ?? null,
      created_at: this.instant(),
    });
    const head: RequirementDetailDto = {
      requirement_id: id,
      kind,
      title,
      external_ref: nullableText(body['external_ref']) ?? null,
      feature_node_id: nullableText(body['feature_node_id']) ?? null,
      parent_requirement_id: nullableText(body['parent_requirement_id']) ?? null,
      head_version_no: 1,
      version: 1,
      created_at: version.created_at,
      updated_at: version.created_at,
      body: text,
      content_hash: version.content_hash,
      head_version_id: version.version_id,
      deleted_at: null,
    };
    this.requirements(project).set(id, { head, versions: [version] });
    return answer('createRequirement', this.written(head), { status: 201 });
  }

  private update(
    request: HttpRequest<unknown>,
    project: string,
    id: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const variant = variantFor('updateRequirement');
    if (variant !== 'ok') return findFixtureEntry('updateRequirement', variant);
    const state = this.requirements(project).get(id);
    if (state === undefined || state.head.deleted_at !== null) {
      return findFixtureEntry('updateRequirement', 'not-found');
    }
    if (request.headers.get('If-Match') !== requirementEtag(state.head.version)) {
      return findFixtureEntry('updateRequirement', 'precondition-failed');
    }
    const body = objectBody(request);
    if (body['title'] !== undefined && (textOf(body['title'])?.trim() ?? '') === '') {
      return findFixtureEntry('updateRequirement', 'validation-title');
    }
    const parent = nullableText(body['parent_requirement_id']);
    if (parent !== undefined && parent !== null && this.cycles(project, id, parent)) {
      return findFixtureEntry('updateRequirement', 'parent-cycle');
    }
    const next = this.edited(state.head, body);
    if (JSON.stringify(next) === JSON.stringify(state.head)) {
      return answer('updateRequirement', this.written(state.head), {
        etag: requirementEtag(state.head.version),
      });
    }
    const committed = { ...next, version: state.head.version + 1, updated_at: this.instant() };
    this.append(state, committed, 'manual', nullableText(body['reason']) ?? null);
    state.head = committed;
    return answer('updateRequirement', this.written(committed), {
      etag: requirementEtag(committed.version),
    });
  }

  private edited(head: RequirementDetailDto, body: Record<string, unknown>): RequirementDetailDto {
    const text = textOf(body['body']);
    return {
      ...head,
      kind: kindOf(body['kind']) ?? head.kind,
      title: textOf(body['title']) ?? head.title,
      external_ref: nullableText(body['external_ref']) ?? head.external_ref,
      feature_node_id: nullableText(body['feature_node_id']) ?? head.feature_node_id,
      parent_requirement_id:
        'parent_requirement_id' in body
          ? (nullableText(body['parent_requirement_id']) ?? null)
          : head.parent_requirement_id,
      body: text ?? head.body,
      content_hash: text === undefined ? head.content_hash : bodyDigest(text),
    };
  }

  /** Whether making `parent` the parent of `id` would put `id` among its own ancestors. */
  private cycles(project: string, id: string, parent: string): boolean {
    const all = this.requirements(project);
    for (let at: string | null = parent, hops = 0; at !== null && hops < 64; hops += 1) {
      if (at === id) return true;
      at = all.get(at)?.head.parent_requirement_id ?? null;
    }
    return false;
  }

  private remove(
    request: HttpRequest<unknown>,
    project: string,
    id: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const variant = variantFor('deleteRequirement');
    if (variant !== 'ok') return findFixtureEntry('deleteRequirement', variant);
    const state = this.requirements(project).get(id);
    if (state === undefined) return findFixtureEntry('deleteRequirement', 'not-found');
    if (request.headers.get('If-Match') !== requirementEtag(state.head.version)) {
      return findFixtureEntry('deleteRequirement', 'precondition-failed');
    }
    state.head = {
      ...state.head,
      deleted_at: this.instant(),
      version: state.head.version + 1,
    };
    return answer('deleteRequirement', undefined, { status: 204 });
  }

  private versions(
    request: HttpRequest<unknown>,
    project: string,
    id: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const variant = variantFor('listRequirementVersions');
    const limit =
      Number(queryParameter(request.urlWithParams, 'limit') ?? '') || DEFAULT_HISTORY_PAGE;
    const cursor = queryParameter(request.urlWithParams, 'cursor');
    const state = this.requirements(project).get(id);
    const page = (rows: RequirementVersionDto[], size = limit) =>
      pageOf(rows, (row) => row.version_id, size, cursor);
    switch (variant) {
      case 'ok':
        return state
          ? answer('listRequirementVersions', page(state.versions))
          : findFixtureEntry('listRequirementVersions', 'not-found');
      case 'three-versions-restored-v1':
        return answer('listRequirementVersions', page(this.restoredHistory()));
      case 'source-author-reason':
        return answer('listRequirementVersions', page(this.attributedHistory(true)));
      case 'null-author-reason':
        return answer('listRequirementVersions', page(this.attributedHistory(false)));
      case 'byte-limited-page':
        return answer('listRequirementVersions', page(this.bulkyHistory(), SMALL_PAGE));
      case 'history-page-2':
        return answer('listRequirementVersions', page(this.plainHistory(), SMALL_PAGE));
      case 'partial-error':
        return cursor === null
          ? answer('listRequirementVersions', page(this.plainHistory(), SMALL_PAGE))
          : findFixtureEntry('listRequirementVersions', 'error');
      default:
        return findFixtureEntry('listRequirementVersions', variant);
    }
  }

  private restoredHistory(): RequirementVersionDto[] {
    const first = 'Draft one.';
    const restored = versionRow(9, 3, first, {
      reason: 'Back to the agreed wording.',
      author_membership_id: newUuid(),
    });
    return [restored, versionRow(9, 2, 'Draft two, reworded.'), versionRow(9, 1, first)];
  }

  private attributedHistory(attributed: boolean): RequirementVersionDto[] {
    const sources = ['ai', 'tracker', 'import', 'manual'] as const;
    return sources.map((source, index) =>
      versionRow(9, sources.length - index, 'Body from ' + source + '.', {
        source,
        author_membership_id: attributed ? newUuid() : null,
        reason: attributed ? 'Change via ' + source : null,
      }),
    );
  }

  private bulkyHistory(): RequirementVersionDto[] {
    return [5, 4, 3, 2, 1].map((no) => versionRow(9, no, unicodeBody() + ' #' + no));
  }

  private plainHistory(): RequirementVersionDto[] {
    return [5, 4, 3, 2, 1].map((no) => versionRow(9, no, 'Revision ' + no + '.'));
  }

  private restore(
    request: HttpRequest<unknown>,
    project: string,
    id: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const variant = variantFor('restoreRequirement');
    if (variant !== 'ok') return findFixtureEntry('restoreRequirement', variant);
    const state = this.requirements(project).get(id);
    const body = objectBody(request);
    const source = state?.versions.find((row) => row.version_id === body['version_id']);
    if (state === undefined || source === undefined) {
      return findFixtureEntry('restoreRequirement', 'not-found');
    }
    if (request.headers.get('If-Match') !== requirementEtag(state.head.version)) {
      return findFixtureEntry('restoreRequirement', 'restore-412');
    }
    const reason = textOf(body['reason'])?.trim() ?? '';
    if (reason === '') return findFixtureEntry('restoreRequirement', 'restore-reason-required');
    const committed: RequirementDetailDto = {
      ...state.head,
      body: source.body,
      content_hash: source.content_hash,
      version: state.head.version + 1,
      updated_at: this.instant(),
    };
    this.append(state, committed, 'manual', reason);
    state.head = committed;
    return answer('restoreRequirement', this.written(committed), {
      etag: requirementEtag(committed.version),
    });
  }

  /** Stores one more version under `head`, which is updated to point at it. */
  private append(
    state: RequirementState,
    head: RequirementDetailDto,
    source: RequirementVersionDto['source'],
    reason: string | null,
  ): void {
    const version = versionRow(9, state.head.head_version_no + 1, head.body, {
      version_id: newUuid(),
      source,
      reason,
      created_at: head.updated_at,
    });
    head.head_version_no = version.version_no;
    head.head_version_id = version.version_id;
    state.versions.unshift(version);
  }

  private written(head: RequirementDetailDto): RequirementWriteResponse {
    return {
      requirement_id: head.requirement_id,
      version_id: head.head_version_id,
      version_no: head.head_version_no,
      version: head.version,
      content_hash: head.content_hash,
    };
  }

  private requirements(project: string): Map<string, RequirementState> {
    const known = this.projects.get(project);
    if (known !== undefined) return known;
    const seeded = new Map(
      seedRequirements().map((state) => [state.head.requirement_id, state] as const),
    );
    this.projects.set(project, seeded);
    return seeded;
  }

  /** Ascending instants for the rows the scenario writes, after every seeded one. */
  private instant(): string {
    this.appended += 1;
    return seedInstant(2000 + this.appended);
  }
}
