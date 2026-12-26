import { parsePinnedCase } from './manual-run.model';

/** The served shape: the pinned version's stored content, whose `steps` is the steps document. */
const stored = {
  code: 'TC-1',
  title: 'Sign in',
  precondition: null,
  steps: {
    steps: [
      { no: 1, action: 'Open the screen', expected: 'It shows', data: 'user-1' },
      { no: 2, action: 'Sign in', expected: 'The dashboard shows' },
    ],
  },
};

describe('parsePinnedCase', () => {
  it('reads each step with its expected result and data from the stored steps document', () => {
    expect(parsePinnedCase(stored).steps).toEqual([
      { no: 1, action: 'Open the screen', expected: 'It shows', data: 'user-1' },
      { no: 2, action: 'Sign in', expected: 'The dashboard shows', data: null },
    ]);
  });

  it.each([undefined, null, {}, { steps: null }, 'steps'])(
    'shows no steps for a document it cannot read (%s)',
    (steps) => {
      expect(parsePinnedCase({ ...stored, steps }).steps).toEqual([]);
    },
  );
});
