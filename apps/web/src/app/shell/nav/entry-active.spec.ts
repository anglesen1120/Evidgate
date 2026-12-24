import { isEntryIdActive } from './entry-active';

describe('isEntryIdActive', () => {
  it.each([
    ['runs', false],
    ['trackers', true],
    ['no-such-entry', false],
  ])('answers for %s as the production build serves it', (id, open) => {
    expect(isEntryIdActive(id)).toBe(open);
  });
});
