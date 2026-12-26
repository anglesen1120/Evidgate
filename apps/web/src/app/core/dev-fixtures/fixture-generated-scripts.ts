// The generated-scripts fixture scenario: one synthetic project behind the list, detail, content,
// file list, file download, approve, stability-check, activate, retire and testability routes. Each screen state is reached
// by a script id (state, lint, runs, revision) or by the operation's `fixture.variant.<operation>`
// toggle; writes mutate this scenario's state so a re-read shows their result, and only ids the
// corpus holds are answered — anything else falls through to the rest of the backend.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import type { GeneratedScriptListResponse, ProjectTestabilityDto } from '@evidgate/sdk';
import type { FixtureEntry } from './fixture-catalog';
import { answer } from './fixture-requirement-seed';
import { queryParameter } from './fixture-routes';
import { DEFAULT_FIXTURE_VARIANT } from './fixture-toggles';
import { refusalFor, unprocessable } from './fixture-generated-scripts-answers';
import { scriptFileDownload, scriptFileList } from './fixture-generated-scripts-files';
import {
  NAMED_SPECS,
  TESTABILITY_VARIANTS,
  type ScriptSpec,
  type ScriptState,
} from './fixture-generated-scripts-corpus';
import { FILLER_SPECS } from './fixture-generated-scripts-filler';
import {
  ScriptsFixtureState,
  detailOf,
  listItemOf,
  type ScriptMutable,
} from './fixture-generated-scripts-state';
import { GeneratedScriptsFixtureWrites } from './fixture-generated-scripts-writes';

const LIST_DEFAULT_LIMIT = 20;
const LIST_MAX_LIMIT = 100;
const CURSOR_PREFIX = 's810-offset-';
const UUID_PATTERN = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

const LIST_FORBIDDEN = 'authoring:read is required to read the generated scripts of this project.';
const DETAIL_FORBIDDEN = 'authoring:read is required to read this generated script.';
const CONTENT_FORBIDDEN =
  'authoring:read is required to read the stored source of this generated script.';
const TESTABILITY_FORBIDDEN =
  "authoring:read is required to read this project's testability score.";

const LIST_VARIANTS: Readonly<Record<string, true>> = {
  ok: true,
  empty: true,
  'two-pages': true,
  'repeated-cursor': true,
  hundred: true,
};

interface ListQuery {
  readonly state: string | null;
  readonly caseId: string | null;
  readonly revision: string | null;
  readonly limit: number;
  readonly offset: number;
}

function isScriptState(value: string): value is ScriptState {
  return value === 'draft' || value === 'active' || value === 'flaky' || value === 'retired';
}

function listQuery(
  request: HttpRequest<unknown>,
  operation: string,
  variant: string,
): ListQuery | FixtureEntry {
  const url = request.urlWithParams;
  const state = queryParameter(url, 'state');
  if (state !== null && !isScriptState(state)) {
    return unprocessable(request, operation, '/state', 'invalid');
  }
  const caseId = queryParameter(url, 'case');
  if (caseId !== null && !UUID_PATTERN.test(caseId)) {
    return unprocessable(request, operation, '/case', 'invalid');
  }
  const revision = queryParameter(url, 'revision_state');
  if (revision !== null && revision !== 'none' && revision !== 'approved') {
    return unprocessable(request, operation, '/revision_state', 'invalid');
  }
  const variantPage = variant === 'two-pages' || variant === 'repeated-cursor';
  let limit = variantPage ? 4 : LIST_DEFAULT_LIMIT;
  const limitParam = queryParameter(url, 'limit');
  if (limitParam !== null) {
    const parsed = /^\d+$/.test(limitParam) ? Number(limitParam) : Number.NaN;
    if (!Number.isInteger(parsed) || parsed < 1 || parsed > LIST_MAX_LIMIT) {
      return unprocessable(request, operation, '/limit', 'invalid');
    }
    limit = parsed;
  }
  let offset = 0;
  const cursorParam = queryParameter(url, 'cursor');
  if (cursorParam !== null) {
    const digits = cursorParam.startsWith(CURSOR_PREFIX)
      ? cursorParam.slice(CURSOR_PREFIX.length)
      : '';
    if (!/^\d+$/.test(digits)) return unprocessable(request, operation, '/cursor', 'invalid');
    offset = Number(digits);
  }
  return { state, caseId, revision, limit, offset };
}

function datasetOf(variant: string): readonly ScriptSpec[] {
  if (variant === 'hundred') return FILLER_SPECS;
  if (variant === 'two-pages') return NAMED_SPECS.slice(0, 8);
  if (variant === 'repeated-cursor') return NAMED_SPECS.slice(0, 6);
  return NAMED_SPECS;
}

function matchesQuery(row: ScriptMutable, query: ListQuery): boolean {
  return (
    (query.state === null || row.state === query.state) &&
    (query.caseId === null || row.spec.caseId === query.caseId) &&
    (query.revision === null || (row.revision === null ? 'none' : 'approved') === query.revision)
  );
}

function nextCursorFor(
  variant: string,
  offset: number,
  pageSize: number,
  total: number,
): string | null {
  const nextOffset = offset + pageSize;
  if (variant === 'repeated-cursor') {
    // The server hands back the cursor just followed, so the page visibly stalls instead of ending.
    return CURSOR_PREFIX + (offset > 0 && nextOffset >= total ? offset : nextOffset);
  }
  return nextOffset < total ? CURSOR_PREFIX + nextOffset : null;
}

export class GeneratedScriptsFixtureScenario {
  private readonly state = new ScriptsFixtureState();
  private readonly writes = new GeneratedScriptsFixtureWrites(this.state);

  entry(
    request: HttpRequest<unknown>,
    relativePath: string,
    variantFor: (operation: string) => string,
  ): FixtureEntry | undefined {
    const artifactId = /^\/artifacts\/([^/]+)\/download-url$/.exec(relativePath)?.[1];
    if (artifactId !== undefined) {
      return request.method === 'GET'
        ? scriptFileDownload(request, artifactId, variantFor)
        : undefined;
    }
    const rest = /^\/projects\/[^/]+\/(.+)$/.exec(relativePath)?.[1];
    if (rest === undefined) return undefined;
    if (rest === 'generated-scripts') {
      return request.method === 'GET'
        ? this.list(request, variantFor('listGeneratedScripts'))
        : undefined;
    }
    if (rest === 'testability') {
      return request.method === 'GET'
        ? this.testability(request, variantFor('getProjectTestability'))
        : undefined;
    }
    const match =
      /^generated-scripts\/([^/]+)(?:\/(content|artifacts|approve|stability-check|activate|retire))?$/.exec(
        rest,
      );
    const scriptId = match?.[1];
    if (scriptId === undefined) return undefined;
    const tail = match?.[2];
    if (tail === undefined) {
      return request.method === 'GET'
        ? this.detail(request, scriptId, variantFor('getGeneratedScript'))
        : undefined;
    }
    if (request.method === 'GET' && tail === 'content') {
      return this.content(request, scriptId, variantFor('getGeneratedScriptContent'));
    }
    if (request.method === 'GET' && tail === 'artifacts') {
      return this.state.mutableOf(scriptId) === undefined
        ? undefined
        : scriptFileList(request, scriptId, variantFor('listGeneratedScriptArtifacts'));
    }
    if (request.method !== 'POST') return undefined;
    if (tail === 'approve') {
      return this.writes.approve(request, scriptId, variantFor('approveGeneratedScript'));
    }
    if (tail === 'stability-check') {
      return this.writes.stabilityCheck(
        request,
        scriptId,
        variantFor('checkGeneratedScriptStability'),
      );
    }
    if (tail === 'activate') {
      return this.writes.activate(request, scriptId, variantFor('activateGeneratedScript'));
    }
    if (tail === 'retire') {
      return this.writes.retire(request, scriptId, variantFor('retireGeneratedScript'));
    }
    return undefined;
  }

  private list(request: HttpRequest<unknown>, variant: string): FixtureEntry | undefined {
    const operation = 'listGeneratedScripts';
    const refusal = refusalFor(request, operation, variant, LIST_FORBIDDEN);
    if (refusal !== undefined) return refusal;
    if (!Object.hasOwn(LIST_VARIANTS, variant)) return undefined;
    if (variant === 'empty') {
      const empty: GeneratedScriptListResponse = { items: [], next_cursor: null };
      return answer(operation, empty);
    }
    const parsed = listQuery(request, operation, variant);
    if ('document' in parsed) return parsed;
    const rows = datasetOf(variant)
      .map((spec) => this.state.mutableOf(spec.id))
      .filter((row): row is ScriptMutable => row !== undefined)
      .filter((row) => matchesQuery(row, parsed));
    const page = rows.slice(parsed.offset, parsed.offset + parsed.limit);
    const body: GeneratedScriptListResponse = {
      items: page.map(listItemOf),
      next_cursor: nextCursorFor(variant, parsed.offset, page.length, rows.length),
    };
    return answer(operation, body);
  }

  private detail(
    request: HttpRequest<unknown>,
    scriptId: string,
    variant: string,
  ): FixtureEntry | undefined {
    const state = this.state.mutableOf(scriptId);
    if (state === undefined) return undefined;
    const operation = 'getGeneratedScript';
    const refusal = refusalFor(request, operation, variant, DETAIL_FORBIDDEN);
    if (refusal !== undefined) return refusal;
    if (variant !== DEFAULT_FIXTURE_VARIANT) return undefined;
    return answer(operation, detailOf(state), { etag: `"${state.version}"` });
  }

  private content(
    request: HttpRequest<unknown>,
    scriptId: string,
    variant: string,
  ): FixtureEntry | undefined {
    const state = this.state.mutableOf(scriptId);
    if (state === undefined) return undefined;
    const operation = 'getGeneratedScriptContent';
    const refusal = refusalFor(request, operation, variant, CONTENT_FORBIDDEN);
    if (refusal !== undefined) return refusal;
    if (variant !== DEFAULT_FIXTURE_VARIANT) return undefined;
    return answer(
      operation,
      {
        script_id: scriptId,
        content_hash: state.spec.contentHash,
        content: state.spec.content,
      },
      { etag: `"${state.version}"`, headers: { 'Cache-Control': 'no-store' } },
    );
  }

  private testability(request: HttpRequest<unknown>, variant: string): FixtureEntry | undefined {
    const operation = 'getProjectTestability';
    const refusal = refusalFor(request, operation, variant, TESTABILITY_FORBIDDEN);
    if (refusal !== undefined) return refusal;
    if (!Object.hasOwn(TESTABILITY_VARIANTS, variant)) return undefined;
    const body: ProjectTestabilityDto | undefined = TESTABILITY_VARIANTS[variant];
    return body === undefined ? undefined : answer(operation, body);
  }
}
