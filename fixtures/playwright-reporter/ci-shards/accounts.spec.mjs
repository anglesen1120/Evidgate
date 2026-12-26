// Shard 1 of 3.
import { expect, test } from '@playwright/test';

const id = (description) => ({ annotation: { type: 'evidgate.id', description } });

test('opens an account', id('0198a000-0000-7000-8000-0000000c0101'), () => {
  expect('open').toContain('pen');
});

test('closes an account', id('0198a000-0000-7000-8000-0000000c0102'), () => {
  expect([1, 2]).toHaveLength(2);
});
