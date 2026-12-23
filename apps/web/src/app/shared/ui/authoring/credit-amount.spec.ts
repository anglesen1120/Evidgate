import { creditDecimal } from './credit-amount';

describe('creditDecimal', () => {
  it.each([
    [0, '0'],
    [1, '0.000001'],
    [500_000, '0.5'],
    [1_240_000_000, '1240'],
    [1_000_001, '1.000001'],
    [-250_000, '-0.25'],
    [Number.MAX_SAFE_INTEGER, '9007199254.740991'],
  ])('renders %s micro-credits as %s', (micro, expected) => {
    expect(creditDecimal(micro)).toBe(expected);
  });
});
