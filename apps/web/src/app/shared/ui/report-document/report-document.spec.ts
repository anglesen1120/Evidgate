import { describe, expect, it } from 'vitest';
import {
  SCOPE_ID,
  REQ_STALE,
  HOSTILE,
  basePayload,
  parseOk,
  blocksOf,
  applyAt,
  withChanges,
  at,
  h2,
  h3,
  p,
  t,
  CASES,
  EXEC,
  PLAN,
  TRACE,
} from './report-document.testing';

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
      { ...t(['Title'], [['Release 1.0']]), copyIds: [SCOPE_ID] },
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

  it.each(['', undefined])('names a scope entry without a title by its id (title %j)', (title) => {
    const payload = withChanges([
      [['sections', 0, 'data', 'scope', 'selected'], [{ id: SCOPE_ID, title }]],
    ]);
    expect(blocksOf(parseOk(payload), 'test_plan')[2]).toEqual({
      ...t(['Title'], [[SCOPE_ID]]),
      copyIds: [SCOPE_ID],
    });
  });

  it('uses the report language for fixed headers and closed-set values', () => {
    const document = parseOk(withChanges([[['language'], 'vi']]));
    const plan = blocksOf(document, 'test_plan');
    expect(plan[2]).toEqual({ ...t(['Tiêu đề'], [['Release 1.0']]), copyIds: [SCOPE_ID] });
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
