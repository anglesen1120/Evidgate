import { listPlaceOf } from './release-list-place';

const SIZES = [20, 50];
const PLACE = { page: 2, pageSize: 20, cursors: [null, 'c2'] };

describe('listPlaceOf', () => {
  it('reads the place kept for the same project', () => {
    expect(listPlaceOf({ releaseList: { projectId: 'p-1', ...PLACE } }, 'p-1', SIZES)).toEqual(
      PLACE,
    );
  });

  it.each([
    ['no state', null],
    ['no place', { navigationId: 3 }],
    ['a cleared place', { releaseList: null }],
    ['another project', { releaseList: { projectId: 'p-2', ...PLACE } }],
    ['page zero', { releaseList: { projectId: 'p-1', ...PLACE, page: 0 } }],
    ['an unoffered page size', { releaseList: { projectId: 'p-1', ...PLACE, pageSize: 500 } }],
    ['too few cursors', { releaseList: { projectId: 'p-1', ...PLACE, page: 3 } }],
    [
      'a cursor that is no text',
      { releaseList: { projectId: 'p-1', ...PLACE, cursors: [null, 7] } },
    ],
  ])('ignores %s', (_, state) => {
    expect(listPlaceOf(state, 'p-1', SIZES)).toBeNull();
  });
});
