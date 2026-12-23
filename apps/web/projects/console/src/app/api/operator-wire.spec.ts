// The operator routes are not in the OpenAPI document, so `fixtures/operator-console/*.json` is
// their shared description: the .NET suite checks the real responses against the same files, and
// this suite checks that the console's readers accept them and name every member they need.

import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

import { describe, expect, it } from 'vitest';

import { readHistoryWire, readSessionWire, readSettingsWire } from './operator-wire';

type Step = string | number;

function load(name: string): unknown {
  const file = resolve(process.cwd(), '../../fixtures/operator-console', name);
  return JSON.parse(readFileSync(file, 'utf8')) as unknown;
}

function child(node: unknown, step: Step): unknown {
  if (Array.isArray(node) && typeof step === 'number') return node[step];
  if (typeof node === 'object' && node !== null && typeof step === 'string') {
    return (node as Record<string, unknown>)[step];
  }
  throw new Error(`the fixture has nothing at ${String(step)}`);
}

/** A copy of the fixture with the member at `path` removed, as a renamed member would look. */
function without(root: unknown, path: readonly Step[]): unknown {
  const copy = structuredClone(root);
  const last = path[path.length - 1];
  const holder = path.slice(0, -1).reduce(child, copy);
  if (typeof holder !== 'object' || holder === null || typeof last !== 'string') {
    throw new Error('the path does not end in an object member');
  }
  if (!Reflect.deleteProperty(holder, last)) throw new Error(`cannot remove ${last}`);
  return copy;
}

const SESSION_MEMBERS: readonly (readonly Step[])[] = [
  ['display_id'],
  ['idle_expires_at'],
  ['absolute_expires_at'],
  ['signed_in_recently'],
];

const SETTINGS_MEMBERS: readonly (readonly Step[])[] = [
  ['group'],
  ['schema_version'],
  ['revision'],
  ['revision', 'id'],
  ['revision', 'seq'],
  ['revision', 'actor_type'],
  ['revision', 'created_at'],
  ['fields'],
  ['secrets'],
  ['secrets', 'api_key', 'configured'],
];

const HISTORY_MEMBERS: readonly (readonly Step[])[] = [
  ['items'],
  ['items', 0, 'id'],
  ['items', 0, 'seq'],
  ['items', 0, 'actor_type'],
  ['items', 0, 'created_at'],
  ['items', 0, 'schema_version'],
  ['items', 0, 'after'],
  ['items', 0, 'new_hash'],
  ['items', 0, 'changed_secrets'],
];

describe('operator wire fixtures', () => {
  it('reads the session body', () => {
    expect(readSessionWire(load('session.json'))).toEqual({
      displayId: '0192f3a4-7b1c-7a55-9d3e-5b2f6c8e1a40',
      idleExpiresAt: '2026-12-23T09:30:00+00:00',
      absoluteExpiresAt: '2026-12-23T17:00:00+00:00',
      signedInRecently: true,
    });
  });

  it('reads the settings view with its revision and secret slot', () => {
    const view = readSettingsWire(load('settings.json'));

    expect(view.group).toBe('test.settings');
    expect(view.revision.seq).toBe(2);
    expect(view.revision.actorId).toBe('0192f3a4-7b1c-7a55-9d3e-5b2f6c8e1a40');
    expect(view.fields).toEqual({ limit: 40, mode: 'beta' });
    expect(view.secrets['api_key']).toEqual({
      configured: true,
      rotatedAt: '2026-12-23T08:45:12+00:00',
    });
  });

  it('reads the history page, the baseline revision included', () => {
    const page = readHistoryWire(load('settings-history.json'));

    expect(page.nextCursor).toBeNull();
    expect(page.items.map((item) => item.seq)).toEqual([2, 1]);
    expect(page.items[0]?.changedSecrets).toEqual(['api_key']);
    expect(page.items[0]?.before).toEqual({ limit: 25, mode: 'alpha' });
    expect(page.items[1]).toMatchObject({
      predecessorId: null,
      before: null,
      previousHash: null,
      actorId: null,
      requestId: null,
    });
  });

  it.each(SESSION_MEMBERS)('refuses a session body without %j', (...path) => {
    expect(() => readSessionWire(without(load('session.json'), path))).toThrow();
  });

  it.each(SETTINGS_MEMBERS)('refuses a settings view without %j', (...path) => {
    expect(() => readSettingsWire(without(load('settings.json'), path))).toThrow();
  });

  it.each(HISTORY_MEMBERS)('refuses a history page without %j', (...path) => {
    expect(() => readHistoryWire(without(load('settings-history.json'), path))).toThrow();
  });

  it('reads an absent optional member as null, a wrong type as a refusal', () => {
    const view = readSettingsWire(without(load('settings.json'), ['revision', 'actor_id']));
    expect(view.revision.actorId).toBeNull();

    const wrong = structuredClone(load('settings.json')) as { revision: { seq: unknown } };
    wrong.revision.seq = '2';
    expect(() => readSettingsWire(wrong)).toThrow();
  });
});
