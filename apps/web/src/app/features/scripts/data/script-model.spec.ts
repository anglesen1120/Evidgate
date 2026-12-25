import { convertToParamMap } from '@angular/router';

import {
  SCRIPT_LIST_PAGE_SIZES,
  SCRIPT_QUERY,
  filtersFromParams,
  listPlaceOf,
  openScriptFromParams,
  scriptListHistoryState,
  type ScriptListFilters,
  type ScriptListPlace,
} from './script-model';

const CASE_ID = '018f0000-0000-7000-8000-00000000c001';
const AUDIT_FILTERS: ScriptListFilters = {
  state: 'flaky',
  caseId: CASE_ID,
  revisionState: 'approved',
};
const OPEN_FILTERS: ScriptListFilters = { state: null, caseId: null, revisionState: null };
const PLACE: ScriptListPlace = {
  projectId: 'p-1',
  page: 2,
  pageSize: 20,
  cursors: [null, 'c2'],
};

describe('filtersFromParams', () => {
  it('reads the known filters from the URL query', () => {
    const params = convertToParamMap({
      [SCRIPT_QUERY.state]: 'flaky',
      [SCRIPT_QUERY.caseId]: CASE_ID,
      [SCRIPT_QUERY.revision]: 'approved',
    });
    expect(filtersFromParams(params)).toEqual(AUDIT_FILTERS);
  });

  it.each(['..', '.', 'p1', ''])('opens no script for the address value "%s"', (value) => {
    expect(openScriptFromParams(convertToParamMap({ script: value }))).toBeNull();
  });

  it('opens the script an id in the address names', () => {
    const id = '018f0000-0000-7000-8000-00000000a001';
    expect(openScriptFromParams(convertToParamMap({ script: id }))).toBe(id);
  });

  it('treats absent filters as unfiltered', () => {
    expect(filtersFromParams(convertToParamMap({}))).toEqual(OPEN_FILTERS);
  });

  it.each([
    ['an unknown state', { state: 'broken' }],
    ['an unknown revision state', { revision: 'pending' }],
    ['a case that is not a uuid', { case: 'AUTH-001' }],
    ['a case id of the wrong length', { case: '018f0000-0000-7000-8000-00000000c00' }],
  ])('ignores %s', (_, query) => {
    expect(filtersFromParams(convertToParamMap(query))).toEqual(OPEN_FILTERS);
  });

  it('lists the offered page sizes with the default first', () => {
    expect(SCRIPT_LIST_PAGE_SIZES).toEqual([20, 50, 100]);
  });
});

describe('listPlaceOf', () => {
  it('round-trips a filtered place through the history state written for it', () => {
    const state = scriptListHistoryState('p-1', AUDIT_FILTERS, PLACE);
    expect(listPlaceOf({ navigationId: 3, ...state }, 'p-1', AUDIT_FILTERS)).toEqual(PLACE);
  });

  it('round-trips an unfiltered place', () => {
    const state = scriptListHistoryState('p-1', OPEN_FILTERS, PLACE);
    expect(listPlaceOf(state, 'p-1', OPEN_FILTERS)).toEqual(PLACE);
  });

  it('keeps the filters beside the place and no source text', () => {
    const state = scriptListHistoryState('p-1', AUDIT_FILTERS, PLACE);
    expect(Object.keys(state.scriptList).sort()).toEqual([
      'cursors',
      'filters',
      'page',
      'pageSize',
      'projectId',
    ]);
  });

  it.each([
    ['no state', null],
    ['no place', { navigationId: 3 }],
    ['a cleared place', { scriptList: null }],
    ['another project', { scriptList: { ...PLACE, projectId: 'p-2', filters: AUDIT_FILTERS } }],
    ['other filters', { scriptList: { ...PLACE, filters: OPEN_FILTERS } }],
    [
      'a different state filter',
      { scriptList: { ...PLACE, filters: { ...AUDIT_FILTERS, state: 'draft' } } },
    ],
    ['missing filters', { scriptList: { ...PLACE } }],
    [
      'malformed filters',
      {
        scriptList: {
          ...PLACE,
          filters: { state: 'broken', caseId: null, revisionState: null },
        },
      },
    ],
    ['page zero', { scriptList: { ...PLACE, filters: AUDIT_FILTERS, page: 0 } }],
    ['a page that is not whole', { scriptList: { ...PLACE, filters: AUDIT_FILTERS, page: 1.5 } }],
    ['an unoffered page size', { scriptList: { ...PLACE, filters: AUDIT_FILTERS, pageSize: 500 } }],
    ['too few cursors', { scriptList: { ...PLACE, filters: AUDIT_FILTERS, page: 3 } }],
    [
      'a cursor that is no text',
      { scriptList: { ...PLACE, filters: AUDIT_FILTERS, cursors: [null, 7] } },
    ],
  ])('ignores %s', (_, state) => {
    expect(listPlaceOf(state, 'p-1', AUDIT_FILTERS)).toBeNull();
  });
});
