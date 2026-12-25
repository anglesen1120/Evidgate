import { readStep, withStep } from './step-address';

const BASE = 'https://host.test/en/orgs/o1/onboarding/p1';

describe('onboarding step address', () => {
  it('reads only a whole step number of the wizard', () => {
    expect(readStep(`${BASE}?step=4`)).toBe(4);
    for (const asked of ['', '0', '6', '1.5', '04', 'enabled', '-1']) {
      expect(readStep(`${BASE}?step=${asked}`)).toBeNull();
    }
    expect(readStep(BASE)).toBeNull();
  });

  it('sets the step and keeps the other query parts and the fragment', () => {
    expect(withStep(`${BASE}?a=1#onboarding-resources`, 2)).toBe(
      '/en/orgs/o1/onboarding/p1?a=1&step=2#onboarding-resources',
    );
  });

  it('drops the step when none is asked for', () => {
    expect(withStep(`${BASE}?step=2`, null)).toBe('/en/orgs/o1/onboarding/p1');
  });

  it('leaves an address that already says it alone', () => {
    expect(withStep(`${BASE}?step=2`, 2)).toBeNull();
    expect(withStep(BASE, null)).toBeNull();
  });
});
