// The case catalogue behind the coverage scenarios (`fixture-requirement-coverage.ts`): which cases
// a set of links reaches, their latest closed-manual-run results and the counts over them.
//
// Dev-only, like the rest of `core/dev-fixtures`: see the module comment of `fixture-toggles.ts`.

import type {
  ManualOutcomeCountsDto,
  RequirementCoverageCaseDto,
  RequirementCoverageResultDto,
} from '@evidgate/sdk';
import { newUuid } from '../http/random-id';
import { AUTHORING_CASES } from './fixture-authoring-cases';
import { itemId } from './fixture-authoring-items';
import type { StoredLink as Link } from './fixture-requirement-review';

type CatalogCase = Pick<RequirementCoverageCaseDto, 'case_id' | 'code' | 'title' | 'state'> & {
  item: string;
  automated: string[];
};

type CaseResults = Readonly<Partial<Record<string, RequirementCoverageResultDto['status']>>>;

export function caseId(n: number): string {
  return 'a7130000-0000-4000-b000-' + n.toString(16).padStart(12, '0');
}

export const CATALOG: readonly CatalogCase[] = [
  {
    case_id: caseId(1),
    code: 'TC-001',
    title: 'Pay with a valid card',
    state: 'approved',
    item: itemId(1),
    automated: [newUuid()],
  },
  {
    case_id: caseId(2),
    code: 'TC-002',
    title: 'Pay with a card that needs 3-D Secure',
    state: 'draft',
    item: itemId(1),
    automated: [],
  },
  {
    case_id: caseId(3),
    code: 'TC-003',
    title: 'Declined card keeps the cart',
    state: 'approved',
    item: itemId(2),
    automated: [],
  },
  {
    case_id: caseId(4),
    code: 'TC-004',
    title: 'Old decline wording',
    state: 'retired',
    item: itemId(2),
    automated: [],
  },
  // The manual cases the requirement link dialog lists, so linking one is a known target.
  ...AUTHORING_CASES.map((row) => ({
    case_id: row.case_id,
    code: row.code,
    title: row.title,
    state: row.state,
    item: row.checklist_item_id,
    automated: [],
  })),
];

/** The latest closed-run result per case id; a case without a row is `not_executed`. */
const CASE_RESULTS: CaseResults = {
  [caseId(1)]: 'passed',
  [caseId(3)]: 'failed',
  [caseId(4)]: 'blocked',
  ...Object.fromEntries(AUTHORING_CASES.slice(0, 1).map((row) => [row.case_id, 'skipped'])),
};

function caseResult(
  status: RequirementCoverageResultDto['status'] | undefined,
): Pick<RequirementCoverageCaseDto, 'result_availability' | 'latest_result'> {
  if (status === undefined) return { result_availability: 'not_executed', latest_result: null };
  return {
    result_availability: 'recorded',
    latest_result: {
      status,
      executed_at: '2026-12-20T09:30:00Z',
      manual_run_id: 'a7130000-0000-4000-d000-000000000001',
    },
  };
}

function linkPath(direct: boolean, viaItem: boolean): RequirementCoverageCaseDto['link_path'] {
  if (direct && viaItem) return 'both';
  return direct ? 'direct' : 'via_item';
}

export function coverageCases(
  links: readonly Link[],
  results = CASE_RESULTS,
): RequirementCoverageCaseDto[] {
  const rows: RequirementCoverageCaseDto[] = [];
  for (const entry of CATALOG) {
    const direct = links.some((link) => link.manual_test_case_id === entry.case_id);
    const viaItem = links.some((link) => link.checklist_item_id === entry.item);
    if (!direct && !viaItem) continue;
    rows.push({
      case_id: entry.case_id,
      code: entry.code,
      title: entry.title,
      state: entry.state,
      checklist_item_id: entry.item,
      link_path: linkPath(direct, viaItem),
      automated_case_ids: entry.automated,
      ...caseResult(results[entry.case_id]),
    });
  }
  return rows;
}

export function generatedCases(count: number): RequirementCoverageCaseDto[] {
  return Array.from({ length: count }, (_, index) => ({
    case_id: caseId(100 + index),
    code: 'TC-' + (100 + index),
    title: 'Generated case ' + (100 + index),
    state: 'approved',
    checklist_item_id: itemId(1),
    link_path: 'via_item',
    automated_case_ids: [],
    ...caseResult(index % 2 === 0 ? 'passed' : undefined),
  }));
}

export function resultCounts(cases: readonly RequirementCoverageCaseDto[]): ManualOutcomeCountsDto {
  const counts = {
    total: cases.length,
    passed: 0,
    failed: 0,
    blocked: 0,
    skipped: 0,
    not_executed: 0,
  };
  for (const row of cases) counts[row.latest_result?.status ?? 'not_executed'] += 1;
  return counts;
}
