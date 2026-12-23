import { describe, expect, it } from 'vitest';

import { candidateGroups, rolesForAction } from './locators.js';

describe('candidateGroups', () => {
  it('orders role, label, test id, text, then css and shares one role strategy', () => {
    const groups = candidateGroups('Email', ['textbox', 'searchbox']);
    expect(groups).toEqual([
      [
        { strategy: 'role', value: 'textbox', name: 'Email' },
        { strategy: 'role', value: 'searchbox', name: 'Email' },
      ],
      [{ strategy: 'label', value: 'Email' }],
      [{ strategy: 'testid', value: 'Email' }],
      [{ strategy: 'text', value: 'Email' }],
    ]);
  });

  it('adds a css group only for a strict #id token', () => {
    expect(candidateGroups('#login-form', ['button']).at(-1)).toEqual([
      { strategy: 'css', value: '#login-form' },
    ]);
    expect(candidateGroups('#1bad', [])).toEqual([
      [{ strategy: 'label', value: '#1bad' }],
      [{ strategy: 'testid', value: '#1bad' }],
      [{ strategy: 'text', value: '#1bad' }],
    ]);
    expect(candidateGroups('#a b', [])).toHaveLength(3);
  });

  it('returns no candidates for an empty or over-long name', () => {
    expect(candidateGroups('', ['button'])).toEqual([]);
    expect(candidateGroups('x'.repeat(201), ['button'])).toEqual([]);
  });
});

describe('rolesForAction', () => {
  it('uses the named element kind when given and the action fit otherwise', () => {
    expect(rolesForAction('click', { name: 'Next', kind: 'link' })).toEqual(['link']);
    expect(rolesForAction('click', { name: 'Next', kind: null })).toEqual([
      'button',
      'link',
      'menuitem',
      'tab',
    ]);
    expect(rolesForAction('fill', { name: 'Email', kind: null })).toEqual([
      'textbox',
      'searchbox',
      'spinbutton',
    ]);
    expect(rolesForAction('select', { name: 'Country', kind: null })).toEqual([
      'combobox',
      'listbox',
    ]);
  });
});
