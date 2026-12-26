// Shard 2 of 3, with the one failure of the set.
import { expect, test } from '@playwright/test';

const id = (description) => ({ annotation: { type: 'evidgate.id', description } });

test('totals an invoice', id('0198a000-0000-7000-8000-0000000c0201'), () => {
  expect(10 * 3).toBe(30);
});

test('applies the tax rate', id('0198a000-0000-7000-8000-0000000c0202'), () => {
  expect(0.1 + 0.2).toBe(0.3);
});
