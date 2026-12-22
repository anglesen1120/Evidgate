import { describe, expect, it } from 'vitest';
import {
  parseReportDocument,
  type ReportBlock,
  type ReportDocument,
  type ReportSectionId,
} from './report-document';

type Json = Record<string, unknown>;
type Path = readonly (string | number)[];
type Malformed = readonly [name: string, path: Path, value?: unknown];

const SCOPE_ID = 'scope-1';
const REQ_LINKED = { id: 'req-1', ref: 'REQ-1', title: 'Login works', version_no: 2 };
const REQ_STALE = { id: 'req-2', ref: null, title: 'Legacy login', version_no: 1 };
const CASE_LINKED = { id: 'case-1', code: 'TC-1', title: 'Signs in' };
const CASE_UNLINKED = { id: 'case-2', code: 'TC-2', title: 'Unlinked case' };
const ITEM_REF = { id: 'item-1', title: 'Checklist item' };
const HOSTILE =
  '=SUM(1+1)\n+1\n-1\n@A1\n\t=1\n\r=1\n<b>x</b><script>&amp;\u0001\u000b Tiếng Việt 😀';
const PLAN: Path = ['sections', 0, 'data'];
const CASES: Path = ['sections', 1, 'data'];
const TRACE: Path = ['sections', 2, 'data'];
const EXEC: Path = ['sections', 3, 'data'];

function testPlanData(): Json {
  return {
    title: 'Test plan',
    scope: {
      label: 'Scope',
      kind: 'release',
      kind_label: 'Release',
      selected: [{ id: SCOPE_ID, title: 'Release 1.0' }],
    },
    requirements: {
      label: 'Requirements',
      items: [
        { ...REQ_LINKED, kind: 'user_story' },
        { ...REQ_STALE, kind: 'spec_section' },
      ],
    },
    priorities: {
      label: 'Priorities',
      items: [
        { priority: 'high', checklist_items: 2, cases: 3 },
        { priority: 'low', checklist_items: 0, cases: 1 },
      ],
    },
    strategy: { label: 'Strategy', text: 'Run smoke tests', empty_note: null },
    environment: { label: 'Environment', text: null, empty_note: 'Not provided' },
  };
}

function testCasesData(): Json {
  return {
    title: 'Test cases',
    labels: {
      precondition: 'Precondition',
      step: 'Step',
      action: 'Action',
      data: 'Data',
      expected: 'Expected',
      linked_requirements: 'Linked requirements',
      stale_requirements: 'Stale requirements',
    },
    groups: [
      {
        feature_id: 'feature-1',
        feature_title: 'Login',
        feature_path: 'Auth / Login',
        cases: [
          {
            ...CASE_LINKED,
            description: 'Valid user signs in',
            precondition: 'Account exists',
            priority: 'high',
            state: 'approved',
            version_no: 1,
            steps: [
              { no: 1, action: 'Open login', data: 'n/a', expected: 'Form shown' },
              { no: null, action: 'Submit', data: null, expected: 'Dashboard shown' },
            ],
            requirements: [REQ_LINKED],
            stale_requirements: [
              { id: REQ_STALE.id, ref: 'REQ-OLD', title: 'Stale login', version_no: 1 },
            ],
          },
        ],
      },
    ],
  };
}

function traceabilityData(): Json {
  return {
    title: 'Traceability',
    counts: {
      requirements: 2,
      covered_requirements: 1,
      uncovered_requirements: 1,
      cases: 2,
      unlinked_cases: 1,
      stale_links: 2,
    },
    labels: {
      covered: 'Covered',
      uncovered_requirements: 'Uncovered requirements',
      unlinked_cases: 'Unlinked cases',
      stale_links: 'Stale links',
      stale_note: 'A stale link pins an earlier version.',
      pinned_version: 'Pinned version',
      current_version: 'Current version',
      requirements: 'Requirements',
      cases: 'Cases',
    },
    requirement_rows: [
      {
        requirement: REQ_LINKED,
        status: 'covered',
        cases: [CASE_LINKED],
        items: [ITEM_REF],
        stale_cases: [],
      },
      {
        requirement: REQ_STALE,
        status: 'uncovered',
        cases: [],
        items: [],
        stale_cases: [CASE_LINKED],
      },
    ],
    case_rows: [
      {
        case: CASE_LINKED,
        status: 'linked',
        requirements: [REQ_LINKED],
        stale_requirements: [REQ_STALE],
      },
      { case: CASE_UNLINKED, status: 'unlinked', requirements: [], stale_requirements: [] },
    ],
    uncovered_requirements: [{ requirement: REQ_STALE, has_stale_link: true }],
    unlinked_cases: [CASE_UNLINKED],
    stale_links: [
      {
        requirement: REQ_STALE,
        pinned_version_no: 1,
        current_version_no: 2,
        case: CASE_LINKED,
        item: null,
      },
      {
        requirement: REQ_LINKED,
        pinned_version_no: 1,
        current_version_no: 2,
        case: null,
        item: ITEM_REF,
      },
    ],
  };
}

function executionData(): Json {
  return {
    title: 'Execution',
    release_decision: {
      label: 'Release decision',
      state: 'recorded',
      decision: 'INCONCLUSIVE',
      reasons_label: 'Reasons',
      reasons: ['manual_evidence_missing', 'scope_narrow'],
    },
    manual: {
      label: 'Manual results',
      state: 'recorded',
      total_cases: 3,
      counts: [
        { key: 'passed', label: 'Passed', count: 1 },
        { key: 'failed', label: 'Failed', count: 0 },
        { key: 'not_executed', label: 'Not executed', count: 2 },
      ],
    },
  };
}

function basePayload(): Json {
  return structuredClone({
    schema_version: 1,
    language: 'en',
    scope: { kind: 'release', selected_ids: [SCOPE_ID] },
    request: { strategy: 'ignored by the renderer', environment: 'ignored too' },
    sections: [
      { id: 'test_plan', data: testPlanData() },
      { id: 'test_cases', data: testCasesData() },
      { id: 'traceability', data: traceabilityData() },
      { id: 'execution', data: executionData() },
    ],
  });
}

function parseOk(payload: Json): ReportDocument {
  const document = parseReportDocument(payload);
  expect(document, 'payload should be renderable').not.toBeNull();
  if (document === null) {
    throw new Error('expected a renderable payload');
  }
  return document;
}

function blocksOf(document: ReportDocument, id: ReportSectionId): ReportBlock[] {
  const section = document.sections.find((candidate) => candidate.id === id);
  if (!section) {
    throw new Error(`missing section ${id}`);
  }
  return section.blocks;
}

function navigate(payload: Json, path: Path): unknown {
  let node: unknown = payload;
  for (const key of path) {
    if (typeof node !== 'object' || node === null) {
      throw new Error(`missing ${String(key)}`);
    }
    node = Array.isArray(node) ? node[Number(key)] : (node as Json)[String(key)];
  }
  return node;
}

function applyAt(payload: Json, path: Path, value?: unknown): void {
  const parent = navigate(payload, path.slice(0, -1));
  const key = path[path.length - 1];
  if (typeof parent !== 'object' || parent === null || key === undefined) {
    throw new Error('bad path');
  }
  if (value === undefined) {
    if (Array.isArray(parent)) {
      parent.splice(Number(key), 1);
    } else {
      delete (parent as Json)[String(key)];
    }
  } else if (Array.isArray(parent)) {
    parent[Number(key)] = value;
  } else {
    (parent as Json)[String(key)] = value;
  }
}

function withChanges(changes: readonly (readonly [Path, unknown])[]): Json {
  const payload = basePayload();
  for (const [path, value] of changes) {
    applyAt(payload, path, value);
  }
  return payload;
}

function expectMalformed(cases: readonly Malformed[]): void {
  for (const [name, path, value] of cases) {
    const payload = basePayload();
    applyAt(payload, path, value);
    expect(parseReportDocument(payload), name).toBeNull();
  }
}

const at = (...parts: (string | number)[]): Path => parts;
const h2 = (text: string): ReportBlock => ({ kind: 'heading', level: 2, text });
const h3 = (text: string): ReportBlock => ({ kind: 'heading', level: 3, text });
const p = (text: string): ReportBlock => ({ kind: 'paragraph', text });
const t = (columns: string[], rows: string[][]): ReportBlock => ({ kind: 'table', columns, rows });

describe('parseReportDocument sample snapshot', () => {
  it('parses every section in snapshot order with its title and language', () => {
    const document = parseOk(basePayload());
    expect(document.language).toBe('en');
    expect(document.sections.map((section) => section.id)).toEqual([
      'test_plan',
      'test_cases',
      'traceability',
      'execution',
    ]);
    expect(document.sections.map((section) => section.title)).toEqual([
      'Test plan',
      'Test cases',
      'Traceability',
      'Execution',
    ]);
  });

  it('maps the test_plan section', () => {
    expect(blocksOf(parseOk(basePayload()), 'test_plan')).toEqual([
      h2('Scope'),
      p('Release'),
      t(['ID', 'Title'], [[SCOPE_ID, 'Release 1.0']]),
      h2('Requirements'),
      t(
        ['Kind', 'Reference', 'Title', 'Version'],
        [
          ['User story', 'REQ-1', 'Login works', '2'],
          ['Spec section', '', 'Legacy login', '1'],
        ],
      ),
      h2('Priorities'),
      t(
        ['Priority', 'Checklist items', 'Cases'],
        [
          ['High', '2', '3'],
          ['Low', '0', '1'],
        ],
      ),
      h2('Strategy'),
      p('Run smoke tests'),
      h2('Environment'),
      p('Not provided'),
    ]);
  });

  it('maps the test_cases section', () => {
    expect(blocksOf(parseOk(basePayload()), 'test_cases')).toEqual([
      h2('Login'),
      p('Auth / Login'),
      h3('TC-1 Signs in'),
      t(
        [],
        [
          ['Priority', 'High'],
          ['State', 'Approved'],
          ['Version', '1'],
          ['Description', 'Valid user signs in'],
          ['Precondition', 'Account exists'],
        ],
      ),
      t(
        ['Step', 'Action', 'Data', 'Expected'],
        [
          ['1', 'Open login', 'n/a', 'Form shown'],
          ['', 'Submit', '', 'Dashboard shown'],
        ],
      ),
      t(['Linked requirements', 'Version'], [['REQ-1 Login works', '2']]),
      t(['Stale requirements', 'Current version'], [['REQ-OLD Stale login', '1']]),
    ]);
  });

  it('maps the traceability section', () => {
    expect(blocksOf(parseOk(basePayload()), 'traceability')).toEqual([
      t(
        [],
        [
          ['Requirements', '2'],
          ['Covered', '1'],
          ['Uncovered requirements', '1'],
          ['Cases', '2'],
          ['Unlinked cases', '1'],
          ['Stale links', '2'],
        ],
      ),
      h2('Requirements'),
      t(
        ['Requirements', 'Version', 'Status', 'Cases', 'Checklist items', 'Stale cases'],
        [
          ['REQ-1 Login works', '2', 'Covered', 'TC-1', 'Checklist item', ''],
          ['Legacy login', '1', 'Uncovered', '', '', 'TC-1'],
        ],
      ),
      h2('Cases'),
      t(
        ['Cases', 'Status', 'Requirements', 'Stale requirements'],
        [
          ['TC-1 Signs in', 'Linked', 'REQ-1', 'Legacy login'],
          ['TC-2 Unlinked case', 'Unlinked', '', ''],
        ],
      ),
      h2('Uncovered requirements'),
      t(['Requirements', 'Version', 'Stale link'], [['Legacy login', '1', 'Yes']]),
      h2('Unlinked cases'),
      t(['Cases'], [['TC-2 Unlinked case']]),
      h2('Stale links'),
      p('A stale link pins an earlier version.'),
      t(
        ['Requirements', 'Pinned version', 'Current version', 'Cases', 'Item'],
        [
          ['Legacy login', '1', '2', 'TC-1 Signs in', ''],
          ['REQ-1', '1', '2', '', 'Checklist item'],
        ],
      ),
    ]);
  });

  it('maps the execution section', () => {
    expect(blocksOf(parseOk(basePayload()), 'execution')).toEqual([
      h2('Release decision'),
      p('INCONCLUSIVE'),
      t(['Reasons'], [['manual_evidence_missing'], ['scope_narrow']]),
      h2('Manual results'),
      t(
        [],
        [
          ['Total cases', '3'],
          ['Passed', '1'],
          ['Failed', '0'],
          ['Not executed', '2'],
        ],
      ),
    ]);
  });

  it('uses the report language for fixed headers and closed-set values', () => {
    const document = parseOk(withChanges([[['language'], 'vi']]));
    const plan = blocksOf(document, 'test_plan');
    expect(plan[2]).toEqual(t(['Mã', 'Tiêu đề'], [[SCOPE_ID, 'Release 1.0']]));
    expect(plan[4]).toEqual(
      t(
        ['Loại', 'Tham chiếu', 'Tiêu đề', 'Phiên bản'],
        [
          ['Câu chuyện người dùng', 'REQ-1', 'Login works', '2'],
          ['Mục đặc tả', '', 'Legacy login', '1'],
        ],
      ),
    );
    expect(plan[6]).toEqual(
      t(
        ['Ưu tiên', 'Mục checklist', 'Ca kiểm thử'],
        [
          ['Cao', '2', '3'],
          ['Thấp', '0', '1'],
        ],
      ),
    );
    const cases = blocksOf(document, 'test_cases');
    expect(cases[3]).toEqual(
      t(
        [],
        [
          ['Ưu tiên', 'Cao'],
          ['Tình trạng', 'Đã duyệt'],
          ['Phiên bản', '1'],
          ['Mô tả', 'Valid user signs in'],
          ['Precondition', 'Account exists'],
        ],
      ),
    );
    expect(cases[6]).toEqual(
      t(['Stale requirements', 'Phiên bản hiện tại'], [['REQ-OLD Stale login', '1']]),
    );
    const trace = blocksOf(document, 'traceability');
    expect(trace[2]).toEqual(
      t(
        [
          'Requirements',
          'Phiên bản',
          'Trạng thái',
          'Cases',
          'Mục checklist',
          'Ca kiểm thử lỗi thời',
        ],
        [
          ['REQ-1 Login works', '2', 'Đã có kiểm thử', 'TC-1', 'Checklist item', ''],
          ['Legacy login', '1', 'Chưa có kiểm thử', '', '', 'TC-1'],
        ],
      ),
    );
    expect(trace[4]).toEqual(
      t(
        ['Cases', 'Trạng thái', 'Requirements', 'Yêu cầu lỗi thời'],
        [
          ['TC-1 Signs in', 'Đã liên kết', 'REQ-1', 'Legacy login'],
          ['TC-2 Unlinked case', 'Chưa liên kết', '', ''],
        ],
      ),
    );
    expect(trace[6]).toEqual(
      t(['Requirements', 'Phiên bản', 'Liên kết lỗi thời'], [['Legacy login', '1', 'Có']]),
    );
    expect(trace[11]).toEqual(
      t(
        ['Requirements', 'Pinned version', 'Current version', 'Cases', 'Hạng mục'],
        [
          ['Legacy login', '1', '2', 'TC-1 Signs in', ''],
          ['REQ-1', '1', '2', '', 'Checklist item'],
        ],
      ),
    );
    const execution = blocksOf(document, 'execution');
    expect(execution[4]).toEqual(
      t(
        [],
        [
          ['Tổng số ca kiểm thử', '3'],
          ['Passed', '1'],
          ['Failed', '0'],
          ['Not executed', '2'],
        ],
      ),
    );
  });

  it('shows a closed-set code the table does not know unchanged', () => {
    const payload = withChanges([
      [at(...PLAN, 'priorities', 'items', 0, 'priority'), 'urgent'],
      [at(...PLAN, 'requirements', 'items', 0, 'kind'), 'spike'],
      [at(...TRACE, 'requirement_rows', 0, 'status'), 'archived'],
    ]);
    const plan = blocksOf(parseOk(payload), 'test_plan');
    expect(plan[4]).toEqual(
      t(
        ['Kind', 'Reference', 'Title', 'Version'],
        [
          ['spike', 'REQ-1', 'Login works', '2'],
          ['Spec section', '', 'Legacy login', '1'],
        ],
      ),
    );
    expect(plan[6]).toEqual(
      t(
        ['Priority', 'Checklist items', 'Cases'],
        [
          ['urgent', '2', '3'],
          ['Low', '0', '1'],
        ],
      ),
    );
    expect(blocksOf(parseOk(payload), 'traceability')[2]).toEqual(
      t(
        ['Requirements', 'Version', 'Status', 'Cases', 'Checklist items', 'Stale cases'],
        [
          ['REQ-1 Login works', '2', 'archived', 'TC-1', 'Checklist item', ''],
          ['Legacy login', '1', 'Uncovered', '', '', 'TC-1'],
        ],
      ),
    );
  });

  it('keeps markup-like and formula-like text verbatim in every section', () => {
    const payload = withChanges([
      [at(...CASES, 'groups', 0, 'cases', 0, 'title'), HOSTILE],
      [at(...CASES, 'groups', 0, 'cases', 0, 'steps', 0, 'action'), HOSTILE],
      [at(...CASES, 'groups', 0, 'cases', 0, 'steps', 0, 'data'), `\t${HOSTILE}`],
      [at(...CASES, 'groups', 0, 'cases', 0, 'steps', 0, 'expected'), `\r${HOSTILE}`],
      [at(...PLAN, 'strategy', 'text'), HOSTILE],
      [at(...TRACE, 'labels', 'stale_note'), HOSTILE],
      [at(...EXEC, 'release_decision', 'decision'), HOSTILE],
      [at(...EXEC, 'release_decision', 'reasons'), [HOSTILE]],
    ]);
    const document = parseOk(payload);
    expect(blocksOf(document, 'test_plan')[8]).toEqual(p(HOSTILE));
    const cases = blocksOf(document, 'test_cases');
    expect(cases[2]).toEqual(h3(`TC-1 ${HOSTILE}`));
    expect(cases[4]).toEqual(
      t(
        ['Step', 'Action', 'Data', 'Expected'],
        [
          ['1', HOSTILE, `\t${HOSTILE}`, `\r${HOSTILE}`],
          ['', 'Submit', '', 'Dashboard shown'],
        ],
      ),
    );
    expect(blocksOf(document, 'traceability')[10]).toEqual(p(HOSTILE));
    const execution = blocksOf(document, 'execution');
    expect(execution[1]).toEqual(p(HOSTILE));
    expect(execution[2]).toEqual(t(['Reasons'], [[HOSTILE]]));
  });

  it('keeps an empty text apart from the snapshot empty note', () => {
    const payload = withChanges([[at(...PLAN, 'strategy', 'text'), '']]);
    const plan = blocksOf(parseOk(payload), 'test_plan');
    expect(plan[8]).toEqual(p(''));
    expect(plan[10]).toEqual(p('Not provided'));
  });

  it('leaves the version cell empty when a requirement carries no numeric version', () => {
    const payload = basePayload();
    applyAt(payload, at(...TRACE, 'requirement_rows', 0, 'requirement', 'version_no'));
    applyAt(payload, at(...TRACE, 'requirement_rows', 1, 'requirement'), {
      ...REQ_STALE,
      version_no: '1',
    });
    applyAt(payload, at(...CASES, 'groups', 0, 'cases', 0, 'stale_requirements'), [
      { id: REQ_STALE.id, ref: null, title: 'Legacy login' },
    ]);
    const trace = blocksOf(parseOk(payload), 'traceability');
    expect(trace[2]).toEqual(
      t(
        ['Requirements', 'Version', 'Status', 'Cases', 'Checklist items', 'Stale cases'],
        [
          ['REQ-1 Login works', '', 'Covered', 'TC-1', 'Checklist item', ''],
          ['Legacy login', '', 'Uncovered', '', '', 'TC-1'],
        ],
      ),
    );
    expect(blocksOf(parseOk(payload), 'test_cases')[6]).toEqual(
      t(['Stale requirements', 'Current version'], [['Legacy login', '']]),
    );
  });
});

describe('parseReportDocument execution states', () => {
  it('renders a manual section with no results as its note, not as zero counts', () => {
    const payload = withChanges([
      [
        at(...EXEC, 'manual'),
        { label: 'Manual results', state: 'none', note: 'No manual execution recorded' },
      ],
    ]);
    const blocks = blocksOf(parseOk(payload), 'execution');
    expect(blocks.slice(3)).toEqual([h2('Manual results'), p('No manual execution recorded')]);
    expect(
      blocks.some((block) => block.kind === 'table' && block.rows.some((row) => row.includes('0'))),
    ).toBe(false);
  });

  it('renders an absent release decision as its note and never as PASS', () => {
    const payload = withChanges([
      [
        at(...EXEC, 'release_decision'),
        { label: 'Release decision', state: 'absent', note: 'No release decision recorded' },
      ],
    ]);
    const blocks = blocksOf(parseOk(payload), 'execution');
    expect(blocks.slice(0, 2)).toEqual([h2('Release decision'), p('No release decision recorded')]);
    expect(blocks[2]).toEqual(h2('Manual results'));
    expect(JSON.stringify(blocks)).not.toContain('PASS');
  });

  it('renders a not-applicable release decision as its note', () => {
    const payload = withChanges([
      [
        at(...EXEC, 'release_decision'),
        {
          label: 'Release decision',
          state: 'not_applicable',
          note: 'A manual scope has no release decision',
        },
      ],
    ]);
    const blocks = blocksOf(parseOk(payload), 'execution');
    expect(blocks[1]).toEqual(p('A manual scope has no release decision'));
    expect(blocks[2]).toEqual(h2('Manual results'));
  });

  it('keeps the recorded manual counts as a header-less table', () => {
    const blocks = blocksOf(parseOk(basePayload()), 'execution');
    expect(blocks[4]).toEqual(
      t(
        [],
        [
          ['Total cases', '3'],
          ['Passed', '1'],
          ['Failed', '0'],
          ['Not executed', '2'],
        ],
      ),
    );
  });
});

describe('parseReportDocument unrenderable payloads', () => {
  it.each([null, undefined, 'text', 42, true, [], [{ id: 'test_plan' }]])(
    'returns null for non-object payload %j',
    (payload) => {
      expect(parseReportDocument(payload)).toBeNull();
    },
  );

  it('returns null when schema_version is missing, wrong or unsupported', () => {
    expectMalformed([
      ['schema_version missing', at('schema_version')],
      ['schema_version 2', at('schema_version'), 2],
      ['schema_version string', at('schema_version'), '1'],
      ['schema_version fraction', at('schema_version'), 1.5],
      ['schema_version null', at('schema_version'), null],
    ]);
  });

  it('returns null when language is missing or outside en/vi', () => {
    expectMalformed([
      ['language missing', at('language')],
      ['language fr', at('language'), 'fr'],
      ['language upper', at('language'), 'EN'],
      ['language number', at('language'), 1],
      ['language null', at('language'), null],
    ]);
  });

  it('returns null when sections is missing, not an array, empty or holds a non-object', () => {
    expectMalformed([
      ['sections missing', at('sections')],
      ['sections object', at('sections'), {}],
      ['sections empty', at('sections'), []],
      ['sections null item', at('sections'), [null]],
      ['sections string item', at('sections'), ['test_plan']],
    ]);
  });

  it('returns null when a section lacks id, names an unknown id or lacks data/title', () => {
    expectMalformed([
      ['section id missing', at('sections', 0, 'id')],
      ['section id unknown', at('sections', 0, 'id'), 'audit_log'],
      ['section id number', at('sections', 0, 'id'), 7],
      ['section data missing', at('sections', 0, 'data')],
      ['section data null', at('sections', 0, 'data'), null],
      ['section data array', at('sections', 0, 'data'), []],
      ['section title missing', at(...PLAN, 'title')],
      ['section title number', at(...PLAN, 'title'), 5],
      [
        'section unknown after valid ones',
        at('sections'),
        [{ id: 'unknown_section', data: { title: 'x' } }],
      ],
    ]);
  });

  it('returns null for malformed test_plan members', () => {
    expectMalformed([
      ['scope missing', at(...PLAN, 'scope')],
      ['scope label missing', at(...PLAN, 'scope', 'label')],
      ['scope label number', at(...PLAN, 'scope', 'label'), 5],
      ['scope kind_label missing', at(...PLAN, 'scope', 'kind_label')],
      ['scope kind_label null', at(...PLAN, 'scope', 'kind_label'), null],
      ['scope selected string', at(...PLAN, 'scope', 'selected'), 'none'],
      ['scope selected null item', at(...PLAN, 'scope', 'selected'), [null]],
      ['scope selected object item', at(...PLAN, 'scope', 'selected'), [{}]],
      ['requirements label missing', at(...PLAN, 'requirements', 'label')],
      ['requirements items object', at(...PLAN, 'requirements', 'items'), {}],
      ['requirements items empty object', at(...PLAN, 'requirements', 'items'), [{}]],
      ['requirements kind object', at(...PLAN, 'requirements', 'items', 1, 'kind'), {}],
      [
        'priorities priority missing',
        at(...PLAN, 'priorities', 'items'),
        [{ checklist_items: 1, cases: 1 }],
      ],
      ['strategy missing', at(...PLAN, 'strategy')],
      ['strategy label missing', at(...PLAN, 'strategy', 'label')],
      ['strategy text number', at(...PLAN, 'strategy', 'text'), 5],
      [
        'environment empty_note missing',
        at(...PLAN, 'environment'),
        { label: 'Environment', text: null },
      ],
      [
        'environment empty_note null',
        at(...PLAN, 'environment'),
        { label: 'Environment', text: null, empty_note: null },
      ],
    ]);
  });

  it('returns null for malformed test_cases members', () => {
    expectMalformed([
      ['labels missing', at(...CASES, 'labels')],
      ['label step missing', at(...CASES, 'labels', 'step')],
      ['label expected number', at(...CASES, 'labels', 'expected'), 5],
      ['groups missing', at(...CASES, 'groups')],
      ['groups null item', at(...CASES, 'groups'), [null]],
      ['group title missing', at(...CASES, 'groups'), [{}]],
      ['group title number', at(...CASES, 'groups', 0, 'feature_title'), 5],
      ['group path number', at(...CASES, 'groups', 0, 'feature_path'), 5],
      ['group cases missing', at(...CASES, 'groups', 0, 'cases')],
      ['group cases null item', at(...CASES, 'groups', 0, 'cases'), [null]],
      ['case missing', at(...CASES, 'groups', 0, 'cases'), [{}]],
      ['case steps missing', at(...CASES, 'groups', 0, 'cases', 0, 'steps')],
      ['case steps empty object', at(...CASES, 'groups', 0, 'cases', 0, 'steps'), [{}]],
      ['step action object', at(...CASES, 'groups', 0, 'cases', 0, 'steps', 0, 'action'), {}],
      ['step number array', at(...CASES, 'groups', 0, 'cases', 0, 'steps', 0, 'no'), []],
      ['case requirements missing', at(...CASES, 'groups', 0, 'cases', 0, 'requirements')],
      [
        'case requirements null item',
        at(...CASES, 'groups', 0, 'cases', 0, 'requirements'),
        [null],
      ],
      [
        'case stale_requirements missing',
        at(...CASES, 'groups', 0, 'cases', 0, 'stale_requirements'),
      ],
      ['case description missing', at(...CASES, 'groups', 0, 'cases', 0, 'description')],
      ['case precondition missing', at(...CASES, 'groups', 0, 'cases', 0, 'precondition')],
      ['case version_no missing', at(...CASES, 'groups', 0, 'cases', 0, 'version_no')],
    ]);
  });

  it('returns null for malformed traceability members and never invents a missing count', () => {
    expectMalformed([
      ['counts missing', at(...TRACE, 'counts')],
      ['count requirements missing', at(...TRACE, 'counts', 'requirements')],
      ['count covered missing', at(...TRACE, 'counts', 'covered_requirements')],
      ['count stale_links object', at(...TRACE, 'counts', 'stale_links'), {}],
      ['trace labels missing', at(...TRACE, 'labels')],
      ['trace label covered missing', at(...TRACE, 'labels', 'covered')],
      ['requirement_rows missing', at(...TRACE, 'requirement_rows')],
      ['requirement row empty', at(...TRACE, 'requirement_rows'), [{}]],
      [
        'requirement row requirement null',
        at(...TRACE, 'requirement_rows', 0, 'requirement'),
        null,
      ],
      ['requirement row status missing', at(...TRACE, 'requirement_rows', 0, 'status')],
      ['requirement row status object', at(...TRACE, 'requirement_rows', 0, 'status'), {}],
      ['requirement row cases missing', at(...TRACE, 'requirement_rows', 0, 'cases')],
      ['requirement row case null item', at(...TRACE, 'requirement_rows', 0, 'cases'), [null]],
      ['requirement row item empty', at(...TRACE, 'requirement_rows', 0, 'items'), [{}]],
      ['requirement row stale_cases missing', at(...TRACE, 'requirement_rows', 0, 'stale_cases')],
      ['case_rows missing', at(...TRACE, 'case_rows')],
      ['case row empty', at(...TRACE, 'case_rows'), [{}]],
      ['case row status missing', at(...TRACE, 'case_rows', 0, 'status')],
      ['case row requirements missing', at(...TRACE, 'case_rows', 0, 'requirements')],
      ['case row stale_requirements missing', at(...TRACE, 'case_rows', 0, 'stale_requirements')],
      ['uncovered_requirements missing', at(...TRACE, 'uncovered_requirements')],
      ['uncovered row empty', at(...TRACE, 'uncovered_requirements'), [{}]],
      [
        'uncovered has_stale_link missing',
        at(...TRACE, 'uncovered_requirements', 0, 'has_stale_link'),
      ],
      ['unlinked_cases missing', at(...TRACE, 'unlinked_cases')],
      ['unlinked case empty', at(...TRACE, 'unlinked_cases'), [{}]],
      ['stale_links missing', at(...TRACE, 'stale_links')],
      ['stale link empty', at(...TRACE, 'stale_links'), [{}]],
      ['stale link pinned missing', at(...TRACE, 'stale_links', 0, 'pinned_version_no')],
      ['stale link current missing', at(...TRACE, 'stale_links', 0, 'current_version_no')],
      ['stale link case missing', at(...TRACE, 'stale_links', 0, 'case')],
      ['stale link case empty', at(...TRACE, 'stale_links', 0, 'case'), {}],
      ['stale link item missing', at(...TRACE, 'stale_links', 0, 'item')],
      ['stale link item string', at(...TRACE, 'stale_links', 0, 'item'), 'x'],
      ['stale note missing', at(...TRACE, 'labels', 'stale_note')],
    ]);
  });

  it('returns null for malformed execution members', () => {
    expectMalformed([
      ['release_decision missing', at(...EXEC, 'release_decision')],
      ['release label missing', at(...EXEC, 'release_decision', 'label')],
      ['release state unknown', at(...EXEC, 'release_decision', 'state'), 'maybe'],
      ['release decision missing', at(...EXEC, 'release_decision', 'decision')],
      ['release reasons_label missing', at(...EXEC, 'release_decision', 'reasons_label')],
      ['release reasons string', at(...EXEC, 'release_decision', 'reasons'), 'none'],
      ['release reasons number item', at(...EXEC, 'release_decision', 'reasons'), [1]],
      ['manual missing', at(...EXEC, 'manual')],
      ['manual label missing', at(...EXEC, 'manual', 'label')],
      ['manual state unknown', at(...EXEC, 'manual', 'state'), 'partial'],
      ['manual total_cases missing', at(...EXEC, 'manual', 'total_cases')],
      ['manual counts missing', at(...EXEC, 'manual', 'counts')],
      ['manual counts null item', at(...EXEC, 'manual', 'counts'), [null]],
      ['manual counts empty item', at(...EXEC, 'manual', 'counts'), [{}]],
      [
        'manual none missing note',
        at(...EXEC, 'manual'),
        { label: 'Manual results', state: 'none' },
      ],
      [
        'manual none note number',
        at(...EXEC, 'manual'),
        { label: 'Manual results', state: 'none', note: 5 },
      ],
    ]);
  });
});
