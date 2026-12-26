// A replacement locator that names an element must keep that name. A port of `KeepsMeaning` and
// `IsFormOf` in the server's locator rules; the wording is the contract's `name_rule`.
import type { ScriptLocator } from './scriptText.js';

/** The only words a rename may add: determiners and "now". A noun could name another thing. */
export const NEUTRAL_WORDS: readonly string[] = [
  'the',
  'a',
  'an',
  'this',
  'your',
  'my',
  'our',
  'now',
  'này',
  'ngay',
];

const neutral = new Set(NEUTRAL_WORDS);
const space = /\p{White_Space}+/u;
const letters = /^\p{L}+$/u;
const amount = /[\p{Nd}\p{Sc}]/u;
const endMarks = '.:*…!?';

function words(text: string): string[] {
  return text.split(space).filter((word) => word.length > 0);
}

/** By hand: an end-anchored regex rescans a long run of marks from each of them. */
function withoutEndMarks(word: string): string {
  let end = word.length;
  while (end > 0 && endMarks.includes(word.charAt(end - 1))) end -= 1;
  return word.slice(0, end);
}

/** The same word, a short ending ("order", "orders") or an end mark. */
function isFormOf(next: string, word: string): boolean {
  const lowerWord = word.toLowerCase();
  if (next.toLowerCase() === lowerWord) return true;
  const core = withoutEndMarks(next).toLowerCase();
  if (!core.startsWith(lowerWord)) return false;
  const ending = core.slice(lowerWord.length);
  if (ending.length === 0) return true;
  return word.length >= 3 && ending.length <= 3 && letters.test(ending);
}

function amounts(text: string): Map<string, number> {
  const counts = new Map<string, number>();
  for (const char of text) {
    if (amount.test(char)) counts.set(char, (counts.get(char) ?? 0) + 1);
  }
  return counts;
}

export function keepsMeaning(old: string, name: string): boolean {
  const before = words(old);
  const after = words(name);
  if (after.length > before.length + 1) return false;
  if (!before.every((word) => after.some((next) => isFormOf(next, word)))) return false;
  const kept = (next: string): boolean =>
    neutral.has(next.toLowerCase()) || before.some((word) => isFormOf(next, word));
  if (!after.every(kept)) return false;
  const had = amounts(old);
  return [...amounts(name)].every(([char, count]) => count <= (had.get(char) ?? 0));
}

/** The words a locator names its element by; a test id and a CSS selector name nothing. */
function namedBy(locator: ScriptLocator): string | undefined {
  if (locator.strategy === 'role') return locator.name;
  return locator.strategy === 'label' || locator.strategy === 'text' ? locator.value : undefined;
}

export function isKnownTestId(locator: ScriptLocator, knownTestIds: readonly string[]): boolean {
  return locator.strategy === 'testid' && knownTestIds.includes(locator.value);
}

/** Whether a replacement loses the name the old locator gave its element. */
export function changesName(
  old: ScriptLocator,
  next: ScriptLocator,
  knownTestIds: readonly string[],
): boolean {
  const name = namedBy(old);
  if (name === undefined) return false;
  const replacement = namedBy(next);
  return replacement === undefined
    ? !isKnownTestId(next, knownTestIds)
    : !keepsMeaning(name, replacement);
}
