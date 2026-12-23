import { describe, expect, it } from 'vitest';
import { parseReportDocument } from './report-document';
import { CASES, EXEC, PLAN, TRACE, at, expectMalformed } from './report-document.testing';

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
