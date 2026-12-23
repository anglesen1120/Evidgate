import { codePointLength, createBody, defaultDraft } from './report-builder.model';
import { topMostNodes } from './report-picker-items';
import { node } from './report-builder.testing';

describe('report builder model', () => {
  it('defaults the report language to the interface locale', () => {
    expect(defaultDraft('vi-VN').language).toBe('vi');
    expect(defaultDraft('en-US').language).toBe('en');
    expect(defaultDraft('fr').language).toBe('en');
  });

  it('counts code points, not UTF-16 units', () => {
    expect(codePointLength('a😀b')).toBe(3);
    expect(codePointLength('😀'.repeat(2000))).toBe(2000);
  });

  it('sends sections in the canonical order and blank texts as null', () => {
    const draft = {
      ...defaultDraft('en'),
      sections: ['execution', 'test_plan'] as const,
      strategy: '  ',
    };
    expect(createBody(draft, ['x'])).toMatchObject({
      sections: ['test_plan', 'execution'],
      strategy: null,
    });
  });

  it('drops a selected node whose grandparent is selected', () => {
    const page = (items: ReturnType<typeof node>[]) => ({
      items,
      nextCursor: null,
      status: 'ready' as const,
      error: null,
    });
    const branches = {
      '': page([node('a', { child_count: 1 })]),
      a: page([node('b', { parent_id: 'a', child_count: 1 })]),
      b: page([node('c', { parent_id: 'b' })]),
    };
    expect(topMostNodes(branches, ['c', 'a'])).toEqual(['a']);
  });
});
