// The manual-run fixture scenario: seeded runs behind the `/projects/{p}/manual-runs` and
// `/manual-runs/{r}` routes, plus the release, environment-revision and permission variants the
// screens need. Every screen state and file state is reachable through the operation's
// `fixture.variant.<operation>` toggle and through file-name triggers.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type { HttpRequest } from '@angular/common/http';
import permissions from '../../../../../../contracts/permissions.json';
import { findFixtureEntry, findFixtureEntryById, type FixtureEntry } from './fixture-catalog';
import { GeneratedCaseRegistry } from './fixture-generated-cases';
import { runReportSource, type RunReportSource } from './fixture-run-report';
import type { ManualRunSummaryDto, ManualRunCaseDto } from '@evidgate/sdk';
import { commonRefusal, refuse, reply, type VariantFor } from './fixture-manual-run-answers';
import { handleComplete, handleDownload, handleUploadUrl } from './fixture-manual-run-files';
import { handleBind, handleClose, handleCreate, handleSummary } from './fixture-manual-run-writes';
import { DEFAULT_FIXTURE_VARIANT } from './fixture-toggles';
import { handleRecord } from './fixture-manual-run-record';
import { manualResultFacts, type ManualResultFacts } from './fixture-manual-run-facts';
import {
  MANUAL_ENV_REVISION,
  MANUAL_RELEASE_DRAFT,
  MANUAL_RELEASE_UNREADABLE,
  MANUAL_RUN_PROJECT,
  countsOf,
  runDto,
  syntheticId,
  type RunRecord,
} from './fixture-manual-run-seed';
import { createManualRunState, nextInstant, type ManualRunState } from './fixture-manual-run-state';
import { queryParameter } from './fixture-routes';

const PROJECT_RUNS = /^\/projects\/([^/]+)\/manual-runs$/;
const RUN_RESULTS = /^\/manual-runs\/([^/]+)\/results$/;
const RUN_UPLOAD = /^\/manual-runs\/([^/]+)\/cases\/([^/]+)\/files\/upload-url$/;
const RUN_COMPLETE = /^\/manual-runs\/([^/]+)\/cases\/([^/]+)\/files\/([^/]+)\/complete$/;
const RUN_SUMMARY = /^\/manual-runs\/([^/]+)\/summary$/;
const RUN_CLOSE = /^\/manual-runs\/([^/]+)\/close$/;
const RUN_RELEASE = /^\/manual-runs\/([^/]+)\/release$/;
const RUN_ONE = /^\/manual-runs\/([^/]+)$/;
const ARTIFACT_DOWNLOAD = /^\/artifacts\/([^/]+)\/download-url$/;
const ENVIRONMENT_REVISION = /^\/environment-revisions\/([^/]+)$/;
const RELEASE_ONE = /^\/releases\/([^/]+)$/;

const DEFAULT_LIMIT = 50;
const EXTRA_LIST_ROWS = 32;
const EXTRA_LIST_BASE = Date.UTC(2026, 10, 1, 8, 0, 0);

/** The codes of the corpus's default session, which a member who also runs tests holds. */
function defaultGrantCodes(): readonly string[] {
  const body = findFixtureEntry('listPermissions', DEFAULT_FIXTURE_VARIANT)?.document.body;
  const { items } = body as { readonly items: ReadonlyArray<{ readonly code: string }> };
  return items.map((row) => row.code);
}

/** The review sessions of the manual-run screens, each a slice of the permission catalog. */
export function manualRunPermissions(variant: string): FixtureEntry | undefined {
  const read = ['authoring:read', 'artifact:read', 'project:read', 'organization:read', 'run:read'];
  const write = [...read, 'authoring:write', 'manual_run:write', 'artifact:write'];
  const codes =
    variant === 'manual-run-write'
      ? write
      : variant === 'manual-run-author'
        ? [...write, ...defaultGrantCodes()]
        : variant === 'manual-run-file'
          ? [...write, 'tracker:create_issue']
          : variant === 'manual-run-read'
            ? read
            : variant === 'manual-run-no-read'
              ? ['project:read', 'organization:read']
              : null;
  if (codes === null) return undefined;
  return {
    name: variant,
    document: {
      operation_id: 'listPermissions',
      variant,
      status: 200,
      headers: {},
      latency_ms: 0,
      body: {
        items: permissions.permissions.filter((entry) => codes.includes(entry.code)),
        next_cursor: null,
      },
    },
  };
}

export class ManualRunsFixtureScenario {
  private readonly state: ManualRunState;

  constructor(generated = new GeneratedCaseRegistry()) {
    this.state = createManualRunState(undefined, generated);
  }

  /** The run a report may be made from, when this scenario holds it in that project. */
  reportSource(project: string, runId: string): RunReportSource | undefined {
    const run = this.run(runId);
    return run?.projectId === project ? runReportSource(run, this.state.generated) : undefined;
  }

  entry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const project = PROJECT_RUNS.exec(path);
    if (project?.[1]) {
      if (request.method === 'GET')
        return this.list(request, project[1], variantFor('listManualRuns'));
      if (request.method === 'POST')
        return this.create(request, project[1], variantFor('createManualRun'));
      return undefined;
    }
    const one = RUN_ONE.exec(path);
    if (one?.[1] && request.method === 'GET')
      return this.get(request, one[1], variantFor('getManualRun'));
    const results = RUN_RESULTS.exec(path);
    if (results?.[1] && request.method === 'POST') {
      const run = this.run(results[1]);
      if (run === undefined) return refuse(request, 'recordManualResult', 404, 'not_found');
      return handleRecord(
        this.state,
        request,
        run,
        norm(variantFor('recordManualResult')),
        'recordManualResult',
      );
    }
    const upload = RUN_UPLOAD.exec(path);
    if (upload?.[1] && upload[2] && request.method === 'POST') {
      const run = this.run(upload[1]);
      if (run === undefined)
        return refuse(request, 'createManualEvidenceUploadUrl', 404, 'not_found');
      return handleUploadUrl(
        this.state,
        request,
        run,
        upload[2],
        norm(variantFor('createManualEvidenceUploadUrl')),
        'createManualEvidenceUploadUrl',
      );
    }
    const complete = RUN_COMPLETE.exec(path);
    if (complete?.[1] && complete[2] && complete[3] && request.method === 'POST') {
      const run = this.run(complete[1]);
      if (run === undefined)
        return refuse(request, 'completeManualEvidenceUpload', 404, 'not_found');
      return handleComplete(
        this.state,
        request,
        run,
        complete[2],
        complete[3],
        norm(variantFor('completeManualEvidenceUpload')),
        'completeManualEvidenceUpload',
      );
    }
    return this.summaryAndReferenceEntry(request, path, variantFor);
  }

  private summaryAndReferenceEntry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const summary = RUN_SUMMARY.exec(path);
    if (summary?.[1] && request.method === 'GET') {
      const run = this.run(summary[1]);
      if (run === undefined) return refuse(request, 'getManualRunSummary', 404, 'not_found');
      return handleSummary(
        this.state,
        request,
        run,
        norm(variantFor('getManualRunSummary')),
        'getManualRunSummary',
      );
    }
    const close = RUN_CLOSE.exec(path);
    if (close?.[1] && request.method === 'POST') {
      const run = this.run(close[1]);
      if (run === undefined) return refuse(request, 'closeManualRun', 404, 'not_found');
      return handleClose(
        this.state,
        request,
        run,
        norm(variantFor('closeManualRun')),
        'closeManualRun',
      );
    }
    const release = RUN_RELEASE.exec(path);
    if (release?.[1] && request.method === 'POST') {
      const run = this.run(release[1]);
      if (run === undefined) return refuse(request, 'bindManualRunRelease', 404, 'not_found');
      return handleBind(
        this.state,
        request,
        run,
        norm(variantFor('bindManualRunRelease')),
        'bindManualRunRelease',
      );
    }
    return this.referenceEntry(request, path, variantFor);
  }

  private referenceEntry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const download = ARTIFACT_DOWNLOAD.exec(path);
    // Other scenarios own other artifacts, under a toggled variant too.
    if (download?.[1] && request.method === 'GET' && this.state.artifacts.has(download[1])) {
      return handleDownload(
        this.state,
        request,
        download[1],
        norm(variantFor('getArtifactDownloadUrl')),
        'getArtifactDownloadUrl',
      );
    }
    const environment = ENVIRONMENT_REVISION.exec(path);
    if (environment?.[1] && request.method === 'GET') {
      return this.environmentRevision(request, environment[1]);
    }
    const releaseOne = RELEASE_ONE.exec(path);
    if (releaseOne?.[1] && request.method === 'GET') {
      // A toggled getRelease variant is served by the release corpus, not by this scenario.
      if (variantFor('getRelease') !== DEFAULT_FIXTURE_VARIANT) return undefined;
      return this.releaseOne(request, releaseOne[1]);
    }
    return undefined;
  }

  private environmentRevision(request: HttpRequest<unknown>, revisionId: string): FixtureEntry {
    if (revisionId !== MANUAL_ENV_REVISION) {
      return refuse(request, 'getEnvironmentRevision', 404, 'not_found');
    }
    return reply(request, 'getEnvironmentRevision', {
      revision_id: MANUAL_ENV_REVISION,
      environment_id: '018f0000-0000-7000-8000-0000000000b1',
      environment_key: 'staging',
      project_id: MANUAL_RUN_PROJECT,
      revision_no: 4,
      revision_hash: 'sha256:' + 'b2'.repeat(32),
      base_urls: { web: 'https://staging.example.test' },
      dependency_versions: {},
      secret_refs: [],
      created_at: '2026-11-20T09:00:00.000Z',
    });
  }

  private run(runId: string): RunRecord | undefined {
    return this.state.runs.find((row) => row.runId === runId);
  }

  /** The filing fixture's view of one result; null when the id is not a seeded or recorded result. */
  resultFacts(resultId: string): ManualResultFacts | null {
    return manualResultFacts(this.state, resultId);
  }

  private list(request: HttpRequest<unknown>, projectId: string, rawVariant: string): FixtureEntry {
    const variant = norm(rawVariant);
    const operation = 'listManualRuns';
    if (variant === 'empty') return reply(request, operation, { items: [], next_cursor: null });
    const common = commonRefusal(request, operation, variant);
    if (common !== undefined) return common;
    const limit = limitOf(request);
    if (limit === null) {
      return refuse(request, operation, 422, 'request_invalid', [
        { path: 'limit', reason: 'out_of_range' },
      ]);
    }
    const cursor = queryParameter(request.urlWithParams, 'cursor');
    if (cursor !== null && cursor !== '' && !/^mc:\d+$/.test(cursor)) {
      return refuse(request, operation, 422, 'request_invalid', [
        { path: 'cursor', reason: 'invalid_cursor' },
      ]);
    }
    if (variant === 'page-two-error' && cursor !== null && cursor !== '') {
      return refuse(request, operation, 503, 'unavailable', [], { retryable: true });
    }
    const offset = cursor?.startsWith('mc:') ? Number(cursor.slice(3)) : 0;
    const rows = this.listRows(projectId, variant === 'many' || variant === 'page-two-error').sort(
      (left, right) =>
        right.created_at.localeCompare(left.created_at) || right.run_id.localeCompare(left.run_id),
    );
    const items = rows.slice(offset, offset + limit);
    const next = offset + items.length < rows.length ? `mc:${offset + items.length}` : null;
    const entry = reply(request, operation, { items, next_cursor: next });
    return variant === 'loading' || variant === 'slow'
      ? withLatency(entry, variant === 'slow' ? 1200 : 60_000)
      : entry;
  }

  private listRows(projectId: string, many: boolean): ManualRunSummaryDto[] {
    const rows: ManualRunSummaryDto[] = this.state.runs
      .filter((run) => run.projectId === projectId)
      .map((run) => ({
        run_id: run.runId,
        name: run.name,
        build_label: run.buildLabel,
        state: run.state,
        environment_revision_id: run.environmentRevisionId,
        release_id: run.releaseId,
        case_count: run.cases.length,
        counts: countsOf(run.cases),
        created_at: run.createdAt,
        closed_at: run.closedAt,
      }));
    if (many) {
      for (let index = 0; index < EXTRA_LIST_ROWS; index += 1) {
        rows.push({
          run_id: syntheticId('018f0000-0000-7000-8800', 'extra-list', index + 1),
          name: `Archived run ${index + 1}`,
          build_label: `storefront 2026.10.${index + 1}`,
          state: 'closed',
          environment_revision_id: null,
          release_id: null,
          case_count: 3,
          counts: { total: 3, passed: 1, failed: 0, blocked: 0, skipped: 0, not_executed: 2 },
          created_at: new Date(EXTRA_LIST_BASE + index * 60_000).toISOString(),
          closed_at: new Date(EXTRA_LIST_BASE + index * 60_000 + 30_000).toISOString(),
        });
      }
    }
    return rows;
  }

  private create(
    request: HttpRequest<unknown>,
    projectId: string,
    rawVariant: string,
  ): FixtureEntry {
    return handleCreate(this.state, request, projectId, norm(rawVariant), 'createManualRun');
  }

  private get(request: HttpRequest<unknown>, runId: string, rawVariant: string): FixtureEntry {
    const operation = 'getManualRun';
    const variant = norm(rawVariant);
    const common = commonRefusal(request, operation, variant);
    if (common !== undefined) return common;
    const run = this.run(runId);
    if (run === undefined) return refuse(request, operation, 404, 'not_found');
    if (variant === 'not-found') return refuse(request, operation, 404, 'not_found');
    const limit = limitOf(request);
    if (limit === null) {
      return refuse(request, operation, 422, 'request_invalid', [
        { path: 'limit', reason: 'out_of_range' },
      ]);
    }
    const cursor = queryParameter(request.urlWithParams, 'cursor');
    if (cursor !== null && cursor !== '' && !/^mc:\d+$/.test(cursor)) {
      return refuse(request, operation, 422, 'request_invalid', [
        { path: 'cursor', reason: 'invalid_cursor' },
      ]);
    }
    if (
      (variant === 'pages-error' || variant === 'page-two-error') &&
      cursor !== null &&
      cursor !== ''
    ) {
      return refuse(request, operation, 503, 'unavailable', [], { retryable: true });
    }
    const offset = cursor?.startsWith('mc:') ? Number(cursor.slice(3)) : 0;
    const rows: ManualRunCaseDto[] = run.cases
      .slice(offset, offset + limit)
      .map((row) => runDto(row));
    const next = offset + rows.length < run.cases.length ? `mc:${offset + rows.length}` : null;
    const entry = reply(request, operation, {
      run_id: run.runId,
      project_id: run.projectId,
      name: run.name,
      build_label: run.buildLabel,
      state: run.state,
      environment_revision_id: run.environmentRevisionId,
      release_id: run.releaseId,
      case_count: run.cases.length,
      counts: countsOf(run.cases),
      created_at: run.createdAt,
      closed_at: run.closedAt,
      manual_evidence_revision_id: run.evidenceRevisionId,
      content_hash: run.contentHash,
      cases: rows,
      next_cursor: next,
    });
    return variant === 'loading' || variant === 'slow'
      ? withLatency(entry, variant === 'slow' ? 1200 : 60_000)
      : entry;
  }

  private releaseOne(request: HttpRequest<unknown>, releaseId: string): FixtureEntry | undefined {
    if (releaseId === MANUAL_RELEASE_DRAFT) {
      return reply(request, 'getRelease', {
        release_id: releaseId,
        project_id: MANUAL_RUN_PROJECT,
        name: 'Storefront 2026.12 draft candidate',
        state: 'draft',
        version: 1,
        created_by: 'user:018f0000-0000-7000-8000-000000000001',
        created_at: '2026-12-01T00:00:00.000Z',
        components: [],
        bound_runs: [],
      });
    }
    if (releaseId === MANUAL_RELEASE_UNREADABLE) {
      return refuse(request, 'getRelease', 403, 'forbidden');
    }
    if (findFixtureEntryById('getRelease', releaseId, 'release_id') !== undefined) return undefined;
    return refuse(request, 'getRelease', 404, 'not_found');
  }
}

function norm(variant: string): string {
  return variant.replace(/_/g, '-');
}

function withLatency(entry: FixtureEntry, latency: number): FixtureEntry {
  return { ...entry, document: { ...entry.document, latency_ms: latency } };
}

function limitOf(request: HttpRequest<unknown>): number | null {
  const raw = queryParameter(request.urlWithParams, 'limit');
  if (raw === null || raw === '') return DEFAULT_LIMIT;
  const value = Number(raw);
  return Number.isInteger(value) && value >= 1 && value <= 200 ? value : null;
}

/** Exported for the contract spec: the state a fresh scenario seeds. */
export const manualRunSeedClock = nextInstant;
