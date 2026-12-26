// The report of one closed manual run: the standard report sections with the run's own name, cases,
// covered requirements and recorded results in place of the sample rows.
//
// Dev-only, like the rest of `core/dev-fixtures`.

import type { CreateTestReportRequest, TestReportDetailDto } from '@evidgate/sdk';
import type { GeneratedCaseRegistry, GeneratedPoolCase } from './fixture-generated-cases';
import type { RunRecord } from './fixture-manual-run-seed';
import {
  buildSection,
  reportLabels,
  type ReportPayloadInput,
  type ReportSectionId,
} from './fixture-report-payload';
import { bodyDigest } from './fixture-requirement-seed';

const STATUSES = ['passed', 'failed', 'blocked', 'skipped', 'not_executed'] as const;

const WORDS = {
  en: {
    kind: 'Manual run',
    passed: 'Passed',
    failed: 'Failed',
    blocked: 'Blocked',
    skipped: 'Skipped',
    not_executed: 'Not executed',
  },
  vi: {
    kind: 'Lượt chạy thủ công',
    passed: 'Đạt',
    failed: 'Không đạt',
    blocked: 'Bị chặn',
    skipped: 'Bỏ qua',
    not_executed: 'Chưa thực thi',
  },
} as const;

type Requirement = NonNullable<GeneratedPoolCase['requirement']>;

export interface RunReportSource {
  readonly runId: string;
  readonly name: string;
  readonly state: 'open' | 'closed';
  readonly cases: RunRecord['cases'];
  /** Which requirement each case of the run covers, by case id. */
  readonly covers: ReadonlyMap<string, Requirement>;
}

export function runReportSource(run: RunRecord, registry: GeneratedCaseRegistry): RunReportSource {
  const covers = new Map<string, Requirement>();
  for (const row of run.cases) {
    const requirement = registry.get(row.manualTestCaseId)?.requirement;
    if (requirement) covers.set(row.manualTestCaseId, requirement);
  }
  return { runId: run.runId, name: run.name, state: run.state, cases: run.cases, covers };
}

function caseRef(row: RunReportSource['cases'][number]) {
  return { id: row.manualTestCaseId, code: row.content.code ?? '', title: row.content.title };
}

interface CoveredCase {
  readonly row: RunReportSource['cases'][number];
  readonly covered: readonly WireRequirement[];
}

/** A requirement as the payload spells it, built from the registry's own shape. */
type WireRequirement = ReturnType<typeof wireRequirement>;

function wireRequirement({ id, externalRef, title, versionNo }: Requirement) {
  return { id, ref: externalRef, title, version_no: versionNo };
}

function testPlan(
  source: RunReportSource,
  language: 'en' | 'vi',
  requirements: readonly WireRequirement[],
) {
  const labels = reportLabels(language);
  return {
    scope: {
      label: labels.scope,
      kind: 'manual_run',
      kind_label: WORDS[language].kind,
      selected: [{ id: source.runId, title: source.name }],
    },
    requirements: {
      label: labels.requirements,
      items: requirements.map((row) => ({ ...row, kind: 'user_story' })),
    },
    priorities: {
      label: labels.priorities,
      items: [
        { priority: 'medium', checklist_items: source.cases.length, cases: source.cases.length },
      ],
    },
  };
}

function testCases(rows: readonly CoveredCase[], language: 'en' | 'vi') {
  return {
    groups: [
      {
        feature_id: null,
        feature_title: reportLabels(language).noFeature,
        feature_path: null,
        cases: rows.map(({ row, covered }) => ({
          ...caseRef(row),
          description: row.content.description ?? '',
          precondition: row.content.precondition ?? '',
          priority: row.content.priority ?? 'medium',
          state: 'approved',
          version_no: row.versionNo,
          // A report step always names its data, null when the case states none.
          steps: row.content.steps.steps.map((step) => ({ ...step, data: step.data ?? null })),
          requirements: covered,
          stale_requirements: [],
        })),
      },
    ],
  };
}

function traceability(rows: readonly CoveredCase[], requirements: readonly WireRequirement[]) {
  const unlinked = rows.filter(({ covered }) => covered.length === 0).map(({ row }) => row);
  return {
    counts: {
      requirements: requirements.length,
      covered_requirements: requirements.length,
      uncovered_requirements: 0,
      cases: rows.length,
      unlinked_cases: unlinked.length,
      stale_links: 0,
    },
    requirement_rows: requirements.map((requirement) => ({
      requirement,
      status: 'covered',
      cases: rows
        .filter(({ covered }) => covered.some((item) => item.id === requirement.id))
        .map(({ row }) => caseRef(row)),
      items: [],
      stale_cases: [],
    })),
    case_rows: rows.map(({ row, covered }) => ({
      case: caseRef(row),
      status: covered.length > 0 ? 'linked' : 'unlinked',
      requirements: covered,
      stale_requirements: [],
    })),
    uncovered_requirements: [],
    unlinked_cases: unlinked.map(caseRef),
    stale_links: [],
  };
}

function execution(source: RunReportSource, language: 'en' | 'vi') {
  return {
    manual: {
      label: reportLabels(language).manualResults,
      state: 'recorded',
      total_cases: source.cases.length,
      counts: STATUSES.map((status) => ({
        label: WORDS[language][status],
        count: source.cases.filter((row) => (row.result?.status ?? 'not_executed') === status)
          .length,
      })),
    },
  };
}

/** The members of each sample section that describe the selection, replaced by the run's own. */
function overrides(source: RunReportSource, language: 'en' | 'vi') {
  const wire = new Map([...source.covers.values()].map((row) => [row.id, wireRequirement(row)]));
  const requirements = [...wire.values()];
  const rows = source.cases.map((row) => ({
    row,
    covered: [wire.get(source.covers.get(row.manualTestCaseId)?.id ?? '')].filter(
      (item) => item !== undefined,
    ),
  }));
  return {
    test_plan: testPlan(source, language, requirements),
    test_cases: testCases(rows, language),
    traceability: traceability(rows, requirements),
    execution: execution(source, language),
    automated_results: {},
  } satisfies Record<ReportSectionId, object>;
}

export function buildRunReport(
  source: RunReportSource,
  request: CreateTestReportRequest,
  ids: { reportId: string; jobId: string; createdAt: string },
): TestReportDetailDto {
  const sections = request.sections as ReportSectionId[];
  const input: ReportPayloadInput = {
    language: request.language,
    scopeKind: 'feature_nodes',
    selectedIds: [source.runId],
    sections,
    strategy: request.strategy ?? null,
    environment: request.environment ?? null,
  };
  const patch = overrides(source, request.language);
  const labels = reportLabels(request.language);
  const payload = {
    schema_version: 1,
    language: request.language,
    scope: { kind: 'manual_run', selected_ids: [source.runId] },
    request: { strategy: input.strategy, environment: input.environment },
    sections: sections.map((id) => ({
      id,
      data: { ...buildSection(id, input, labels), ...patch[id] },
    })),
  };
  return {
    report_id: ids.reportId,
    job_id: ids.jobId,
    scope_kind: 'manual_run',
    language: request.language,
    content_hash: bodyDigest(JSON.stringify(payload)),
    created_at: ids.createdAt,
    schema_version: 1,
    selected_ids: [source.runId],
    sections,
    payload,
  };
}
