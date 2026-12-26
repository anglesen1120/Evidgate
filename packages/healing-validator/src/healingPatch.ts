// The healing patch as an untrusted document: one locator replaced in one step, nothing else.
// `contracts/healing/healing-patch.v1.json` is the schema; this reader accepts exactly that shape.
import { loneSurrogate } from './parse.js';
import { ROLE_PATTERN } from './scriptText.js';

export type PatchStrategy = 'role' | 'label' | 'testid' | 'text' | 'css';

export interface PatchLocatorDocument {
  readonly strategy: PatchStrategy;
  readonly exact: boolean;
  /** Present for `role` only. */
  readonly role?: string;
  /** Present for `role` only. */
  readonly name?: string;
  /** Present for every other strategy. */
  readonly value?: string;
}

export interface HealingPatch {
  readonly schema_version: 1;
  readonly base_script_revision: string;
  readonly base_content_hash: string;
  /** 1-based ordinal of the `test.step`. */
  readonly step_no: number;
  readonly old_locator: PatchLocatorDocument;
  readonly new_locator: PatchLocatorDocument;
}

const STRATEGIES: readonly PatchStrategy[] = ['role', 'label', 'testid', 'text', 'css'];
const MAX_STEP_NO = 200;
const MAX_ROLE_LENGTH = 40;
const MAX_TEXT_LENGTH = 200;

const revisionPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const hashPattern = /^sha256:[0-9a-f]{64}$/;

/**
 * The own data members of a plain object holding no other key, or `undefined`. A map, so that
 * reading an absent member never reaches a prototype.
 */
function plainMembers(
  value: unknown,
  allowed: readonly string[],
): ReadonlyMap<string, unknown> | undefined {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return undefined;
  const prototype: unknown = Object.getPrototypeOf(value);
  if (prototype !== Object.prototype && prototype !== null) return undefined;
  if (Object.getOwnPropertySymbols(value).length > 0) return undefined;
  const members = new Map<string, unknown>();
  for (const key of Object.getOwnPropertyNames(value)) {
    const descriptor = Object.getOwnPropertyDescriptor(value, key);
    if (!allowed.includes(key) || descriptor === undefined || !('value' in descriptor)) {
      return undefined;
    }
    members.set(key, descriptor.value);
  }
  return members;
}

/** A well-formed string of 1 to 200 code points, the schema's bound. */
function boundedText(value: unknown): string | undefined {
  // A code point is at most two UTF-16 units, so a huge string is refused without being walked.
  if (typeof value !== 'string' || value.length > MAX_TEXT_LENGTH * 2) return undefined;
  if (value.length === 0 || loneSurrogate.test(value)) return undefined;
  return Array.from(value).length <= MAX_TEXT_LENGTH ? value : undefined;
}

function isStrategy(value: unknown): value is PatchStrategy {
  return STRATEGIES.some((strategy) => strategy === value);
}

function readLocator(value: unknown): PatchLocatorDocument | undefined {
  const members = plainMembers(value, ['strategy', 'exact', 'role', 'name', 'value']);
  if (members === undefined) return undefined;
  const strategy = members.get('strategy');
  const exact = members.get('exact');
  if (!isStrategy(strategy) || typeof exact !== 'boolean') return undefined;
  if (strategy !== 'role') {
    const target = boundedText(members.get('value'));
    return members.has('role') || members.has('name') || target === undefined
      ? undefined
      : { strategy, exact, value: target };
  }
  const role = members.get('role');
  const name = boundedText(members.get('name'));
  if (members.has('value') || name === undefined || typeof role !== 'string') return undefined;
  return role.length <= MAX_ROLE_LENGTH && ROLE_PATTERN.test(role)
    ? { strategy, exact, role, name }
    : undefined;
}

/** The patch the document describes, or `undefined` for anything outside the closed shape. */
export function readHealingPatch(value: unknown): HealingPatch | undefined {
  const members = plainMembers(value, [
    'schema_version',
    'base_script_revision',
    'base_content_hash',
    'step_no',
    'old_locator',
    'new_locator',
  ]);
  if (members === undefined || members.get('schema_version') !== 1) return undefined;
  const revision = members.get('base_script_revision');
  const hash = members.get('base_content_hash');
  const step = members.get('step_no');
  if (typeof revision !== 'string' || !revisionPattern.test(revision)) return undefined;
  if (typeof hash !== 'string' || !hashPattern.test(hash)) return undefined;
  if (typeof step !== 'number' || !Number.isInteger(step) || step < 1 || step > MAX_STEP_NO) {
    return undefined;
  }
  const oldLocator = readLocator(members.get('old_locator'));
  const newLocator = readLocator(members.get('new_locator'));
  if (oldLocator === undefined || newLocator === undefined) return undefined;
  return {
    schema_version: 1,
    base_script_revision: revision,
    base_content_hash: hash,
    step_no: step,
    old_locator: oldLocator,
    new_locator: newLocator,
  };
}
