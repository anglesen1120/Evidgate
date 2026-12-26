// One pass, one failure, one skip and one test that passes only on its retry.
import { expect, test } from '@playwright/test';

const id = (description) => ({ annotation: { type: 'evidgate.id', description } });

test('adds two entries', id('0198a000-0000-7000-8000-0000000c0001'), () => {
  expect(2 + 3).toBe(5);
});

test('rounds a total half up', id('0198a000-0000-7000-8000-0000000c0002'), () => {
  expect(Math.round(-2.5)).toBe(-3);
});

test.skip('refunds after a capture', id('0198a000-0000-7000-8000-0000000c0003'), () => {});

test('settles on the second attempt', id('0198a000-0000-7000-8000-0000000c0004'), () => {
  expect(test.info().retry).toBe(1);
});
