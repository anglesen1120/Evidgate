// The test-report fixture scenario: paged published reports, idempotent report jobs that progress
// to a published snapshot, failure outcomes, downloads and selectable refusals.

import type { HttpRequest } from '@angular/common/http';
import type {
  CreateTestReportRequest,
  ErrorEnvelopeDetail,
  ReportFormat,
  TestReportDetailDto,
  TestReportJobDto,
  TestReportListResponse,
  TestReportSummaryDto,
} from '@evidgate/sdk';
import { newUuid } from '../http/random-id';
import type { FixtureEntry } from './fixture-catalog';
import { findFixtureEntry } from './fixture-catalog';
import { queryParameter } from './fixture-routes';
import { objectBody } from './fixture-requirements';
import { answer, pageOf, seedInstant } from './fixture-requirement-seed';
import {
  failureOutcomeOfVariant,
  validateCreateReport,
  type ReportFailureOutcome,
} from './fixture-report-validation';
import {
  buildPublishedReport,
  reportDownloadBase64,
  reportDownloadHeaders,
  seedReports,
} from './fixture-report-seed';

type VariantFor = (operation: string) => string;

interface JobState {
  readonly jobId: string;
  readonly request: CreateTestReportRequest;
  readonly outcome: ReportFailureOutcome | null;
  polls: number;
  final: TestReportJobDto | null;
}

interface KeyState {
  readonly canonical: string;
  readonly jobId: string;
}

interface ProjectReports {
  reports: TestReportDetailDto[];
  readonly jobs: Map<string, JobState>;
  readonly keys: Map<string, KeyState>;
}

const COLLECTION = /^\/projects\/([^/]+)\/authoring\/reports$/;
const JOB = /^\/projects\/([^/]+)\/authoring\/reports\/jobs\/([^/]+)$/;
const DOWNLOAD = /^\/projects\/([^/]+)\/authoring\/reports\/([^/]+)\/download$/;
const ONE = /^\/projects\/([^/]+)\/authoring\/reports\/([^/]+)$/;
const DEFAULT_PAGE = 20;

function newestFirst(
  left: { created_at: string; report_id: string },
  right: { created_at: string; report_id: string },
): number {
  return (
    right.created_at.localeCompare(left.created_at) || right.report_id.localeCompare(left.report_id)
  );
}

function summaryOf(detail: TestReportDetailDto): TestReportSummaryDto {
  return {
    report_id: detail.report_id,
    job_id: detail.job_id,
    scope_kind: detail.scope_kind,
    language: detail.language,
    content_hash: detail.content_hash,
    created_at: detail.created_at,
  };
}

function formatOf(value: string | null): ReportFormat | null {
  return value === 'xlsx' || value === 'docx' || value === 'pdf' ? value : null;
}

export class ReportsFixtureScenario {
  private readonly projects = new Map<string, ProjectReports>();
  private appended = 0;

  entry(
    request: HttpRequest<unknown>,
    path: string,
    variantFor: VariantFor,
  ): FixtureEntry | undefined {
    const job = JOB.exec(path);
    if (job?.[1] && job[2] && request.method === 'GET') {
      return this.job(request, job[1], job[2], variantFor);
    }
    const download = DOWNLOAD.exec(path);
    if (download?.[1] && download[2] && request.method === 'GET') {
      return this.download(request, download[1], download[2], variantFor);
    }
    const one = ONE.exec(path);
    if (one?.[1] && one[2] && request.method === 'GET') {
      return this.read(request, one[1], one[2], variantFor);
    }
    const collection = COLLECTION.exec(path);
    if (collection?.[1]) {
      if (request.method === 'GET') return this.list(request, collection[1], variantFor);
      if (request.method === 'POST') return this.create(request, collection[1], variantFor);
    }
    return undefined;
  }

  private response(
    request: HttpRequest<unknown>,
    operation: string,
    body: unknown,
    options: { status?: number; latency?: number; headers?: Record<string, string> } = {},
  ): FixtureEntry {
    const requestId = request.headers.get('X-Request-Id') ?? newUuid();
    return answer(operation, body, {
      ...(options.status === undefined ? {} : { status: options.status }),
      ...(options.latency === undefined ? {} : { latency: options.latency }),
      headers: { 'X-Request-Id': requestId, ...(options.headers ?? {}) },
    });
  }

  private failure(
    request: HttpRequest<unknown>,
    operation: string,
    status: number,
    code: string,
    details: readonly ErrorEnvelopeDetail[] = [],
    headers: Record<string, string> = {},
    retryable = false,
  ): FixtureEntry {
    const requestId = request.headers.get('X-Request-Id') ?? newUuid();
    return answer(
      operation,
      {
        error: {
          code,
          message: 'The report fixture request was refused.',
          request_id: requestId,
          retryable,
          ...(details.length === 0 ? {} : { details }),
        },
      },
      { status, headers: { 'X-Request-Id': requestId, ...headers } },
    );
  }

  private refusal(
    request: HttpRequest<unknown>,
    operation: string,
    variant: string,
  ): FixtureEntry | undefined {
    const normalized = variant.replace(/_/g, '-');
    switch (normalized) {
      case 'forbidden':
        return this.failure(request, operation, 403, 'forbidden');
      case 'project-scope-mismatch':
        return this.failure(request, operation, 403, 'project_scope_mismatch');
      case 'unauthorized':
      case 'unauthenticated':
        return this.failure(request, operation, 401, 'unauthenticated');
      case 'not-found':
        return this.failure(request, operation, 404, 'not_found');
      case 'rate-limited':
      case 'retry-after':
        return this.failure(
          request,
          operation,
          429,
          'rate_limited',
          [],
          { 'Retry-After': '1' },
          true,
        );
      case 'unavailable':
      case 'error':
        return this.failure(
          request,
          operation,
          503,
          'unavailable',
          [],
          { 'Retry-After': '2' },
          true,
        );
      case 'conflict':
        return this.failure(request, operation, 409, 'conflict');
      case 'idempotency-conflict':
        return this.failure(request, operation, 409, 'idempotency_conflict');
      case 'too-large':
      case 'payload-too-large':
        return this.failure(request, operation, 413, 'payload_too_large');
      case 'invalid':
        return this.failure(request, operation, 422, 'request_invalid', [
          { path: '/limit', reason: 'out_of_range' },
        ]);
      case 'invalid-cursor':
        return this.failure(request, operation, 422, 'request_invalid', [
          { path: 'cursor', reason: 'invalid_cursor' },
        ]);
      case 'invalid-limit':
        return this.failure(request, operation, 422, 'request_invalid', [
          { path: 'limit', reason: 'out_of_range' },
        ]);
      case 'unknown-selection':
        return this.failure(request, operation, 422, 'request_invalid', [
          { path: '/selected_ids', reason: 'unknown_selection' },
        ]);
      case 'release-not-active':
        return this.failure(request, operation, 422, 'request_invalid', [
          { path: '/selected_ids', reason: 'release_not_active' },
        ]);
      case 'out-of-range':
        return this.failure(request, operation, 422, 'request_invalid', [
          { path: '/selected_ids', reason: 'out_of_range' },
        ]);
      case 'unsupported-scope':
        return this.failure(request, operation, 422, 'request_invalid', [
          { path: '/scope_kind', reason: 'unsupported_scope' },
        ]);
      case 'unsupported-section':
        return this.failure(request, operation, 422, 'request_invalid', [
          { path: '/sections/0', reason: 'unsupported_section' },
        ]);
      case 'pdf-limit-exceeded':
      case 'report-pdf-limit-exceeded':
        return this.failure(request, operation, 422, 'report_pdf_limit_exceeded', [
          { reason: 'pdf_rows' },
        ]);
      case 'unrenderable':
      case 'report-unrenderable':
        return this.failure(request, operation, 422, 'report_unrenderable');
      case 'unsupported-format':
      case 'unknown-format':
        return this.failure(request, operation, 422, 'request_invalid', [
          { path: '/format', reason: 'unsupported_format' },
        ]);
      case 'missing-key':
        return this.failure(request, operation, 400, 'request_invalid', [
          { path: '/Idempotency-Key', reason: 'required' },
        ]);
      default:
        return undefined;
    }
  }

  /** The frozen snapshot of one report, for the share-link scenario's anonymous read. */
  detail(project: string, report: string): TestReportDetailDto | undefined {
    return this.project(project).reports.find((row) => row.report_id === report);
  }

  private project(project: string): ProjectReports {
    const known = this.projects.get(project);
    if (known !== undefined) return known;
    const seeded: ProjectReports = {
      reports: seedReports(),
      jobs: new Map(),
      keys: new Map(),
    };
    this.projects.set(project, seeded);
    return seeded;
  }

  private limitOf(raw: string | null): number | null {
    if (raw === null || raw === '') return DEFAULT_PAGE;
    const value = Number(raw);
    return Number.isInteger(value) && value >= 1 && value <= 200 ? value : null;
  }

  private list(
    request: HttpRequest<unknown>,
    project: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const raw = variantFor('listTestReports');
    const normalized = raw.replace(/_/g, '-');
    const refusal = this.refusal(request, 'listTestReports', raw);
    if (refusal) return refusal;
    if (normalized === 'empty') {
      return this.response(request, 'listTestReports', { items: [], next_cursor: null });
    }
    if (normalized !== 'ok' && normalized !== 'loading') {
      return (
        findFixtureEntry('listTestReports', raw) ??
        this.failure(request, 'listTestReports', 501, 'fixture_not_found')
      );
    }
    const limit = this.limitOf(queryParameter(request.urlWithParams, 'limit'));
    if (limit === null) {
      return this.failure(request, 'listTestReports', 422, 'request_invalid', [
        { path: 'limit', reason: 'out_of_range' },
      ]);
    }
    const cursor = queryParameter(request.urlWithParams, 'cursor');
    if (cursor !== null && cursor !== '' && !cursor.startsWith('after:')) {
      return this.failure(request, 'listTestReports', 422, 'request_invalid', [
        { path: 'cursor', reason: 'invalid_cursor' },
      ]);
    }
    const rows = [...this.project(project).reports].sort(newestFirst).map(summaryOf);
    const page: TestReportListResponse = pageOf(
      rows,
      (row) => row.report_id,
      limit,
      cursor === '' ? null : cursor,
    );
    return this.response(request, 'listTestReports', page, {
      latency: normalized === 'loading' ? 60_000 : 0,
    });
  }

  private create(
    request: HttpRequest<unknown>,
    project: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const raw = variantFor('createTestReport');
    const normalized = raw.replace(/_/g, '-');
    const outcome = failureOutcomeOfVariant(raw);
    if (outcome === null) {
      const refusal = this.refusal(request, 'createTestReport', raw);
      if (refusal) return refusal;
      if (normalized !== 'ok' && normalized !== 'loading') {
        return (
          findFixtureEntry('createTestReport', raw) ??
          this.failure(request, 'createTestReport', 501, 'fixture_not_found')
        );
      }
    }
    const key = request.headers.get('Idempotency-Key');
    if (key === null || key.trim() === '') {
      return this.failure(request, 'createTestReport', 400, 'request_invalid', [
        { path: '/Idempotency-Key', reason: 'required' },
      ]);
    }
    const body = objectBody(request);
    if (Object.keys(body).length === 0) {
      return this.failure(request, 'createTestReport', 400, 'request_invalid', [
        { path: '/', reason: 'invalid_body' },
      ]);
    }
    const canonical = JSON.stringify(body);
    const state = this.project(project);
    const known = state.keys.get(key);
    if (known) {
      if (known.canonical !== canonical) {
        return this.failure(request, 'createTestReport', 409, 'idempotency_conflict');
      }
      return this.response(request, 'createTestReport', { job_id: known.jobId }, { status: 202 });
    }
    const validation = validateCreateReport(body);
    if (!validation.ok) {
      return this.failure(request, 'createTestReport', 422, 'request_invalid', validation.details);
    }
    const jobId = newUuid();
    state.jobs.set(jobId, { jobId, request: validation.request, outcome, polls: 0, final: null });
    state.keys.set(key, { canonical, jobId });
    return this.response(
      request,
      'createTestReport',
      { job_id: jobId },
      { status: 202, latency: normalized === 'loading' ? 60_000 : 0 },
    );
  }

  private job(
    request: HttpRequest<unknown>,
    project: string,
    jobId: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const raw = variantFor('getTestReportJob');
    const normalized = raw.replace(/_/g, '-');
    const refusal = this.refusal(request, 'getTestReportJob', raw);
    if (refusal) return refusal;
    if (normalized !== 'ok' && normalized !== 'loading' && failureOutcomeOfVariant(raw) === null) {
      return (
        findFixtureEntry('getTestReportJob', raw) ??
        this.failure(request, 'getTestReportJob', 501, 'fixture_not_found')
      );
    }
    const state = this.project(project);
    const job = state.jobs.get(jobId);
    if (job === undefined) return this.failure(request, 'getTestReportJob', 404, 'not_found');
    const forced = failureOutcomeOfVariant(raw);
    const outcome: TestReportJobDto = forced
      ? { job_id: jobId, state: 'failed', report_id: null, failure_reason: forced }
      : this.advance(state, job);
    return this.response(request, 'getTestReportJob', outcome, {
      latency: normalized === 'loading' ? 60_000 : 0,
    });
  }

  private advance(state: ProjectReports, job: JobState): TestReportJobDto {
    if (job.final !== null) return job.final;
    const phase = job.polls;
    job.polls += 1;
    if (phase === 0) {
      return { job_id: job.jobId, state: 'pending', report_id: null, failure_reason: null };
    }
    if (phase === 1) {
      return { job_id: job.jobId, state: 'running', report_id: null, failure_reason: null };
    }
    job.final = this.finish(state, job);
    return job.final;
  }

  private finish(state: ProjectReports, job: JobState): TestReportJobDto {
    if (job.outcome !== null) {
      return { job_id: job.jobId, state: 'failed', report_id: null, failure_reason: job.outcome };
    }
    this.appended += 1;
    const request = job.request;
    const detail = buildPublishedReport({
      reportId: newUuid(),
      jobId: job.jobId,
      // Validation refused the manual-run scope before the job was stored.
      scopeKind: request.scope_kind === 'manual_run' ? 'feature_nodes' : request.scope_kind,
      language: request.language,
      selectedIds: request.selected_ids,
      sections: request.sections,
      strategy: request.strategy ?? null,
      environment: request.environment ?? null,
      createdAt: seedInstant(2000 + this.appended),
    });
    state.reports.unshift(detail);
    return {
      job_id: job.jobId,
      state: 'complete',
      report_id: detail.report_id,
      failure_reason: null,
    };
  }

  private read(
    request: HttpRequest<unknown>,
    project: string,
    reportId: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const raw = variantFor('getTestReport');
    const normalized = raw.replace(/_/g, '-');
    const refusal = this.refusal(request, 'getTestReport', raw);
    if (refusal) return refusal;
    if (normalized !== 'ok' && normalized !== 'loading') {
      return (
        findFixtureEntry('getTestReport', raw) ??
        this.failure(request, 'getTestReport', 501, 'fixture_not_found')
      );
    }
    const detail = this.project(project).reports.find((row) => row.report_id === reportId);
    if (detail === undefined) return this.failure(request, 'getTestReport', 404, 'not_found');
    return this.response(request, 'getTestReport', detail, {
      latency: normalized === 'loading' ? 60_000 : 0,
    });
  }

  private download(
    request: HttpRequest<unknown>,
    project: string,
    reportId: string,
    variantFor: VariantFor,
  ): FixtureEntry {
    const raw = variantFor('downloadTestReport');
    const normalized = raw.replace(/_/g, '-');
    const refusal = this.refusal(request, 'downloadTestReport', raw);
    if (refusal) return refusal;
    if (normalized !== 'ok' && normalized !== 'loading') {
      return (
        findFixtureEntry('downloadTestReport', raw) ??
        this.failure(request, 'downloadTestReport', 501, 'fixture_not_found')
      );
    }
    const format = formatOf(queryParameter(request.urlWithParams, 'format'));
    if (format === null) {
      return this.failure(request, 'downloadTestReport', 422, 'request_invalid', [
        { path: '/format', reason: 'unsupported_format' },
      ]);
    }
    const detail = this.project(project).reports.find((row) => row.report_id === reportId);
    if (detail === undefined) return this.failure(request, 'downloadTestReport', 404, 'not_found');
    const requestId = request.headers.get('X-Request-Id') ?? newUuid();
    return answer('downloadTestReport', reportDownloadBase64(reportId, format), {
      headers: reportDownloadHeaders(reportId, format, requestId),
      latency: normalized === 'loading' ? 60_000 : 0,
    });
  }
}
