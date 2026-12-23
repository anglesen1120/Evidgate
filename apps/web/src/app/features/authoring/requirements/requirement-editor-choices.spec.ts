import type { NodeDto } from '@evidgate/sdk';
import { describe, expect, it, vi } from 'vitest';
import { featureChoices, parentChoices } from './requirement-editor-choices';
import { listRow } from './requirements.testing';

function node(node_id: string, child_count: number): NodeDto {
  return {
    node_id,
    parent_id: null,
    kind: 'module',
    title: node_id,
    position: 0,
    version: 1,
    child_count,
    item_count: 0,
  };
}

describe('parentChoices', () => {
  it('leaves out the requirement itself and everything under it', () => {
    const rows = [
      listRow('grandchild', { parent_requirement_id: 'child' }),
      listRow('self'),
      listRow('child', { parent_requirement_id: 'self' }),
      listRow('other'),
    ];

    expect(parentChoices(rows, 'self').map((choice) => choice.id)).toEqual(['other']);
  });
});

describe('featureChoices', () => {
  it('reads below a node only when it has children', async () => {
    const listTree = vi
      .fn()
      .mockResolvedValueOnce({ items: [node('parent', 1), node('leaf', 0)], next_cursor: null })
      .mockResolvedValueOnce({ items: [node('child', 0)], next_cursor: null });

    const choices = await featureChoices({ listTree }, 'p1', new AbortController().signal);

    expect(choices.map((choice) => choice.id)).toEqual(['parent', 'leaf', 'child']);
    expect(listTree).toHaveBeenCalledTimes(2);
  });

  it('shows a bidi override in a title instead of letting it reorder the label', async () => {
    const hostile = { ...node('node-429002', 0), title: 'Pay \u202Enow' };
    const listTree = vi.fn().mockResolvedValue({ items: [hostile], next_cursor: null });

    const [choice] = await featureChoices({ listTree }, 'p1', new AbortController().signal);

    expect(choice?.label).not.toContain('\u202E');
    expect(choice?.label).toMatch(/Pay ⟨U\+202E⟩now · …429002$/);
  });
});
