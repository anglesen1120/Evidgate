// Shard 3 of 3.
import { expect, test } from '@playwright/test';

const id = (description) => ({ annotation: { type: 'evidgate.id', description } });

test('lists the items', id('0198a000-0000-7000-8000-0000000c0301'), () => {
  expect(['a', 'b']).toContain('b');
});

test('finds an item', id('0198a000-0000-7000-8000-0000000c0302'), () => {
  expect({ sku: 7 }).toEqual({ sku: 7 });
});
