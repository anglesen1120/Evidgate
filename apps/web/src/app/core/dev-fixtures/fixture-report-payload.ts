// The test-report payload shapes mirror the C# section builders and the reads of ReportDocumentMapper,
// so the rendered report screens show the same structures the API snapshot carries.

import {
  automatedResults,
  releaseDecision,
  releaseScopeNote,
  releaseTitle,
} from './fixture-report-release-payload';
import { requirementId, seedInstant } from './fixture-requirement-seed';

export type ReportLanguage = 'vi' | 'en';
export type ReportScopeKind = 'feature_nodes' | 'requirements' | 'release';
export type ReportSectionId =
  'test_plan' | 'test_cases' | 'traceability' | 'execution' | 'automated_results';

export const REPORT_SECTION_IDS: readonly ReportSectionId[] = [
  'test_plan',
  'test_cases',
  'traceability',
  'execution',
];
export const RELEASE_SECTION_IDS: readonly ReportSectionId[] = [
  ...REPORT_SECTION_IDS,
  'automated_results',
];

export const REPORT_FEATURE_NODE_IDS: readonly string[] = Array.from(
  { length: 10 },
  (_, index) => '018f0000-0000-7000-8000-000000000' + String(101 + index),
);

export const REPORT_REQUIREMENT_IDS: readonly string[] = Array.from({ length: 8 }, (_, index) =>
  requirementId(index + 1),
);

export const REPORT_HTML_TITLE = 'Checkout <b>x</b> renders as text';
export const REPORT_HTML_TITLE_CASE_CODE = 'SHOP-604';

const NODE_TITLES: Readonly<Record<string, string>> = Object.fromEntries(
  REPORT_FEATURE_NODE_IDS.map((id, index) => [id, 'Feature node ' + (index + 1)]),
);

const LABELS = {
  en: {
    planTitle: 'Test plan',
    casesTitle: 'Test cases',
    traceabilityTitle: 'Traceability matrix',
    executionTitle: 'Execution',
    scope: 'Scope',
    requirements: 'Requirements',
    priorities: 'Priorities',
    strategy: 'Strategy',
    environment: 'Environment',
    notProvided: 'Not provided',
    precondition: 'Precondition',
    step: 'Step',
    action: 'Action',
    data: 'Data',
    expected: 'Expected result',
    noFeature: 'No feature',
    linkedRequirements: 'Linked requirements',
    staleRequirements: 'Requirements linked at a superseded version',
    covered: 'Covered',
    uncoveredRequirements: 'Uncovered requirements',
    unlinkedCases: 'Unlinked cases',
    staleLinks: 'Stale links',
    staleNote: 'Linked to a superseded requirement version; not counted as coverage',
    pinnedVersion: 'Linked version',
    currentVersion: 'Current version',
    noReleaseDecision: 'no release decision',
    noManualExecution: 'No manual execution recorded',
    releaseDecision: 'Release decision',
    manualResults: 'Manual results',
    featureNodes: 'Feature nodes',
    requirementScope: 'Requirements',
    release: 'Release',
  },
  vi: {
    planTitle: 'Kế hoạch kiểm thử',
    casesTitle: 'Ca kiểm thử',
    traceabilityTitle: 'Ma trận truy vết',
    executionTitle: 'Thực thi',
    scope: 'Phạm vi',
    requirements: 'Yêu cầu',
    priorities: 'Mức ưu tiên',
    strategy: 'Chiến lược kiểm thử',
    environment: 'Môi trường',
    notProvided: 'Chưa cung cấp',
    precondition: 'Điều kiện tiên quyết',
    step: 'Bước',
    action: 'Thao tác',
    data: 'Dữ liệu',
    expected: 'Kết quả mong đợi',
    noFeature: 'Không thuộc tính năng nào',
    linkedRequirements: 'Yêu cầu liên kết',
    staleRequirements: 'Yêu cầu liên kết ở phiên bản đã bị thay thế',
    covered: 'Đã có kiểm thử',
    uncoveredRequirements: 'Yêu cầu chưa có kiểm thử',
    unlinkedCases: 'Ca kiểm thử chưa liên kết yêu cầu',
    staleLinks: 'Liên kết lỗi thời',
    staleNote: 'Liên kết với phiên bản yêu cầu đã bị thay thế; không tính là độ phủ',
    pinnedVersion: 'Phiên bản đã liên kết',
    currentVersion: 'Phiên bản hiện tại',
    noReleaseDecision: 'không có quyết định phát hành',
    noManualExecution: 'Chưa ghi nhận lượt thực thi thủ công nào',
    releaseDecision: 'Quyết định phát hành',
    manualResults: 'Kết quả thủ công',
    featureNodes: 'Nút tính năng',
    requirementScope: 'Yêu cầu',
    release: 'Bản phát hành',
  },
} as const;

export type ReportLabels = (typeof LABELS)[ReportLanguage];

interface RequirementRow {
  readonly id: string;
  readonly ref: string | null;
  readonly title: string;
  readonly kind: string;
  readonly versionNo: number;
}

interface CaseRow {
  readonly id: string;
  readonly code: string;
  readonly title: string;
  readonly description: string;
  readonly precondition: string;
  readonly featureId: string | null;
}

const REQUIREMENTS = [
  {
    id: requirementId(8),
    ref: null,
    title: 'Open question: partial refunds',
    kind: 'other',
    versionNo: 2,
  },
  {
    id: requirementId(2),
    ref: 'JIRA-142',
    title: 'As a shopper I can pay by card',
    kind: 'user_story',
    versionNo: 2,
  },
] as const satisfies readonly RequirementRow[];

const CASES = [
  {
    id: 'b7140000-0000-4000-8000-000000000001',
    code: 'SHOP-501',
    title: 'Checkout pays with a card',
    description: 'A shopper pays and sees confirmation.',
    precondition: 'The cart holds one item.',
    featureId: REPORT_FEATURE_NODE_IDS[0] ?? null,
  },
  {
    id: 'b7140000-0000-4000-8000-000000000002',
    code: 'SHOP-602',
    title: 'Refund appears in order history',
    description: 'A refunded order lists the amount.',
    precondition: 'An admin refunded a paid order.',
    featureId: REPORT_FEATURE_NODE_IDS[0] ?? null,
  },
  {
    id: 'b7140000-0000-4000-8000-000000000003',
    code: REPORT_HTML_TITLE_CASE_CODE,
    title: REPORT_HTML_TITLE,
    description: 'Markup in a case title stays literal text.',
    precondition: 'None.',
    featureId: REPORT_FEATURE_NODE_IDS[0] ?? null,
  },
] as const satisfies readonly CaseRow[];

const COVERED = REQUIREMENTS[1];
const UNCOVERED = REQUIREMENTS[0];
const LINKED_CASE = CASES[0];
const STALE_CASE = CASES[1];
const UNLINKED_CASE = CASES[2];

function requirementRef(requirement: RequirementRow): Record<string, unknown> {
  return {
    id: requirement.id,
    ref: requirement.ref,
    title: requirement.title,
    version_no: requirement.versionNo,
  };
}

function caseRef(testCase: CaseRow): Record<string, unknown> {
  return { id: testCase.id, code: testCase.code, title: testCase.title };
}

function labelsFor(language: ReportLanguage): ReportLabels {
  return LABELS[language];
}

export function reportLabels(language: ReportLanguage): ReportLabels {
  return labelsFor(language);
}

export function reportLabelsById(language: ReportLanguage): Record<string, string> {
  return { ...labelsFor(language) };
}

export interface ReportPayloadInput {
  readonly language: ReportLanguage;
  readonly scopeKind: ReportScopeKind;
  readonly selectedIds: readonly string[];
  readonly sections: readonly ReportSectionId[];
  readonly strategy?: string | null;
  readonly environment?: string | null;
}

function scopeObjects(input: ReportPayloadInput): Record<string, unknown>[] {
  return input.selectedIds.map((id) => ({
    id,
    title:
      input.scopeKind === 'release'
        ? releaseTitle(id)
        : (NODE_TITLES[id] ??
          REQUIREMENTS.find((requirement) => requirement.id === id)?.title ??
          null),
  }));
}

function scopeNote(input: ReportPayloadInput): Record<string, unknown> {
  return input.scopeKind === 'release' ? { scope_note: releaseScopeNote(input.language) } : {};
}

function testPlan(input: ReportPayloadInput, labels: ReportLabels): Record<string, unknown> {
  const covered = COVERED;
  const uncovered = UNCOVERED;
  const requirementRows = [covered, uncovered];
  const kindLabels: Readonly<Record<ReportScopeKind, string>> = {
    feature_nodes: labels.featureNodes,
    requirements: labels.requirementScope,
    release: labels.release,
  };
  return {
    title: labels.planTitle,
    ...scopeNote(input),
    scope: {
      label: labels.scope,
      kind: input.scopeKind,
      kind_label: kindLabels[input.scopeKind],
      selected: scopeObjects(input),
    },
    requirements: {
      label: labels.requirements,
      items: requirementRows.map((requirement) => ({
        ...requirementRef(requirement),
        kind: requirement.kind,
      })),
    },
    priorities: {
      label: labels.priorities,
      items: [
        { priority: 'high', checklist_items: 1, cases: 3 },
        { priority: 'medium', checklist_items: 0, cases: 0 },
      ],
    },
    strategy: {
      label: labels.strategy,
      text: input.strategy ?? null,
      empty_note:
        input.strategy === null || input.strategy === undefined ? labels.notProvided : null,
    },
    environment: {
      label: labels.environment,
      text: input.environment ?? null,
      empty_note:
        input.environment === null || input.environment === undefined ? labels.notProvided : null,
    },
  };
}

function caseObject(testCase: CaseRow): Record<string, unknown> {
  const isLinked = testCase.id === LINKED_CASE?.id;
  const isStale = testCase.id === STALE_CASE?.id;
  const covered = COVERED ?? REQUIREMENTS[0];
  const uncovered = UNCOVERED ?? REQUIREMENTS[0];
  return {
    ...caseRef(testCase),
    description: testCase.description,
    precondition: testCase.precondition,
    priority: 'high',
    state: 'approved',
    version_no: 3,
    steps: [
      { no: 1, action: 'Open checkout', data: 'card 4242', expected: 'Form is ready' },
      { no: 2, action: 'Submit payment', data: null, expected: 'Confirmation appears' },
    ],
    requirements: isLinked && covered ? [requirementRef(covered)] : [],
    stale_requirements: isStale && uncovered ? [requirementRef(uncovered)] : [],
  };
}

function testCases(input: ReportPayloadInput, labels: ReportLabels): Record<string, unknown> {
  const featureId =
    input.scopeKind === 'feature_nodes'
      ? (input.selectedIds[0] ?? REPORT_FEATURE_NODE_IDS[0])
      : null;
  const feature = featureId
    ? REPORT_FEATURE_NODE_IDS.includes(featureId)
      ? featureId
      : null
    : null;
  const cases = CASES.filter((testCase) => !testCase.featureId || !feature || true).map(caseObject);
  return {
    title: labels.casesTitle,
    labels: {
      precondition: labels.precondition,
      step: labels.step,
      action: labels.action,
      data: labels.data,
      expected: labels.expected,
      linked_requirements: labels.linkedRequirements,
      stale_requirements: labels.staleRequirements,
    },
    groups: [
      {
        feature_id: feature,
        feature_title: feature ? (NODE_TITLES[feature] ?? labels.noFeature) : labels.noFeature,
        feature_path: feature ? (NODE_TITLES[feature] ?? null) : null,
        cases,
      },
    ],
  };
}

function traceability(input: ReportPayloadInput, labels: ReportLabels): Record<string, unknown> {
  const covered = COVERED;
  const uncovered = UNCOVERED;
  const linked = LINKED_CASE;
  const stale = STALE_CASE;
  const unlinked = UNLINKED_CASE;
  const requirementRows = [covered, uncovered].map((requirement) => ({
    requirement: requirementRef(requirement),
    status: requirement === uncovered ? 'uncovered' : 'covered',
    cases:
      requirement === covered && linked
        ? [caseRef(linked)]
        : requirement === uncovered && stale
          ? []
          : [],
    items: [],
    stale_cases: requirement === uncovered && stale ? [caseRef(stale)] : [],
  }));
  const caseRows = [
    {
      case: linked,
      status: 'linked',
      requirements: [requirementRef(covered)],
      stale_requirements: [],
    },
    {
      case: stale,
      status: 'stale_only',
      requirements: [],
      stale_requirements: [requirementRef(uncovered)],
    },
    { case: unlinked, status: 'unlinked', requirements: [], stale_requirements: [] },
  ]
    .filter((row) => row.case !== undefined)
    .map((row) => ({
      case: row.case ? caseRef(row.case) : null,
      status: row.status,
      requirements: row.requirements,
      stale_requirements: row.stale_requirements,
    }));
  return {
    title: labels.traceabilityTitle,
    ...scopeNote(input),
    counts: {
      requirements: 2,
      covered_requirements: 1,
      uncovered_requirements: 1,
      cases: 3,
      unlinked_cases: 1,
      stale_links: 1,
    },
    labels: {
      covered: labels.covered,
      uncovered_requirements: labels.uncoveredRequirements,
      unlinked_cases: labels.unlinkedCases,
      stale_links: labels.staleLinks,
      stale_note: labels.staleNote,
      pinned_version: labels.pinnedVersion,
      current_version: labels.currentVersion,
      requirements: labels.requirements,
      cases: labels.casesTitle,
    },
    requirement_rows: requirementRows,
    case_rows: caseRows,
    uncovered_requirements: [{ requirement: requirementRef(uncovered), has_stale_link: true }],
    unlinked_cases: unlinked ? [caseRef(unlinked)] : [],
    stale_links: stale
      ? [
          {
            requirement: requirementRef(uncovered),
            pinned_version_no: 1,
            current_version_no: uncovered.versionNo,
            case: caseRef(stale),
            item: null,
          },
        ]
      : [],
  };
}

function execution(input: ReportPayloadInput, labels: ReportLabels): Record<string, unknown> {
  return {
    title: labels.executionTitle,
    release_decision:
      input.scopeKind === 'release'
        ? releaseDecision(input.language)
        : {
            label: labels.releaseDecision,
            state: 'not_applicable',
            note: labels.noReleaseDecision,
          },
    manual: {
      label: labels.manualResults,
      state: 'none',
      note: labels.noManualExecution,
    },
  };
}

export function buildSection(
  id: ReportSectionId,
  input: ReportPayloadInput,
  labels: ReportLabels,
): Record<string, unknown> {
  if (id === 'test_plan') return testPlan(input, labels);
  if (id === 'test_cases') return testCases(input, labels);
  if (id === 'traceability') return traceability(input, labels);
  if (id === 'automated_results') return automatedResults(input.language);
  return execution(input, labels);
}

export function buildReportPayload(input: ReportPayloadInput): Record<string, unknown> {
  const labels = labelsFor(input.language);
  return {
    schema_version: 1,
    language: input.language,
    scope: { kind: input.scopeKind, selected_ids: [...input.selectedIds] },
    request: { strategy: input.strategy ?? null, environment: input.environment ?? null },
    sections: input.sections.map((id) => ({ id, data: buildSection(id, input, labels) })),
  };
}

/** A stable old instant for seeded report rows, after the requirement seed epoch. */
export function reportSeedInstant(minutes: number): string {
  return seedInstant(minutes);
}
