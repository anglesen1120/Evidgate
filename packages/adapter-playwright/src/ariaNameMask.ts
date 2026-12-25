// Masks the one piece of page text that leaves the customer machine: an element's accessible
// name. A name can repeat a typed value (`aria-labelledby` pointing at an input), so a name that
// contains a dropped value is dropped whole; the rest is masked by shape. Every expression here
// is linear on the bounded names Playwright prints.
import { valueLooksSecret } from '@evidgate/variant';

export interface MaskTools {
  /** The CLI's redaction of registered secrets, authorization headers and URL credentials. */
  readonly redact: (text: string) => string;
  /** The marker a masked span is replaced with. */
  readonly mask: string;
  readonly now?: (() => number) | undefined;
}

/** After this long the remaining names are dropped rather than sent unjudged. */
export const MASK_BUDGET_MS = 100;

/** The most code points of one masked name (the contract's `maxLength`). */
export const MAX_NAME_CODE_POINTS = 200;

/** A shorter value is part of too many ordinary words to say anything about a name. */
const MIN_VALUE_LENGTH = 3;

const PRIVATE_KEY = /-----BEGIN [A-Z0-9 ]{0,40}PRIVATE KEY[\s\S]*/gu;
const JWT = /eyJ[\w-]+\.[\w-]+\.[\w-]*/gu;
const BEARER = /\bbearer\s+[\w.~+/=-]+/giu;
/** Vietnamese "password", "passcode" and "secret key", composed or decomposed. */
const VIETNAMESE_LABELS = String.raw`\b(?:m[aâạậ]\p{Mn}*t\s*(?:kh[aâảẩ]\p{Mn}*u|m[aã]\p{Mn}*)|kh[oó]\p{Mn}*[aá]\p{Mn}*\s*b[ií]\p{Mn}*\s*m[aâạậ]\p{Mn}*t)`;
/** A label and its separator; the rest of the name is the value, spaces included. */
const LABELLED = new RegExp(
  String.raw`((?:password|passwd|pwd|passcode|secret|token|api[\s_-]*key|${VIETNAMESE_LABELS})[\s"“'\x60*_]*[:=]).+`,
  'giu',
);
const EMAIL = /[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+/gu;
const LONG_NUMBER = /\p{Nd}(?:[ .\p{Pd}]?\p{Nd}){5,}/gu;

const WORD_EDGES = new Set([...'"\'()[]<>,;:`!?*~.']);

/** Control characters out, one space between words, one Unicode form. */
function collapse(text: string): string {
  return text
    .replace(/\p{Surrogate}/gu, '\ufffd')
    .replace(/[\p{Cc}\s]+/gu, ' ')
    .trim()
    .normalize('NFC');
}

type Accept = (text: string, start: number, end: number) => boolean;

/** Finds any of the values inside a text; indexed so many values stay cheap. */
function occurrence(values: string[]): (text: string, accept: Accept) => boolean {
  const known = new Set<string>();
  const lengths = new Map<string, Set<number>>();
  for (const value of values) {
    if (value.length < MIN_VALUE_LENGTH) continue;
    known.add(value);
    const head = value.slice(0, MIN_VALUE_LENGTH);
    const sizes = lengths.get(head) ?? new Set<number>();
    lengths.set(head, sizes.add(value.length));
  }
  return (text, accept) => {
    for (let at = 0; at + MIN_VALUE_LENGTH <= text.length; at += 1) {
      for (const size of lengths.get(text.slice(at, at + MIN_VALUE_LENGTH)) ?? []) {
        if (known.has(text.slice(at, at + size)) && accept(text, at, at + size)) return true;
      }
    }
    return false;
  };
}

const WORD_CHARACTER = /[\p{L}\p{M}\p{N}]/u;

/** From this length a value is telling enough to be matched inside a longer word in any case. */
const DISTINCTIVE_LENGTH = 8;

const anywhere: Accept = () => true;
const joined = (text: string, left: number, right: number): boolean =>
  WORD_CHARACTER.test(text.charAt(left)) && WORD_CHARACTER.test(text.charAt(right));
const wholeWordsUnlessLong: Accept = (text, start, end) =>
  end - start >= DISTINCTIVE_LENGTH ||
  (!joined(text, start - 1, start) && !joined(text, end - 1, end));

/**
 * True when the name repeats a dropped value: anywhere as typed. In another case a short value
 * matches only as whole words, so that a chosen `All` does not also remove `Install`.
 */
function containment(values: Iterable<string>): (name: string) => boolean {
  const dropped = Array.from(values, collapse);
  const exact = occurrence(dropped);
  const folded = occurrence(dropped.map((value) => value.toLowerCase()));
  return (name) => exact(name, anywhere) || folded(name.toLowerCase(), wholeWordsUnlessLong);
}

function withoutEdges(word: string): string {
  let start = 0;
  let end = word.length;
  while (start < end && WORD_EDGES.has(word.charAt(start))) start += 1;
  while (end > start && WORD_EDGES.has(word.charAt(end - 1))) end -= 1;
  return word.slice(start, end);
}

/** True for a word that is a secret, or that carries one behind a label, as in `Key:<token>`. */
function holdsSecret(word: string): boolean {
  return (
    valueLooksSecret(word) ||
    valueLooksSecret(withoutEdges(word)) ||
    (/[:=]/u.test(word) && word.split(/[:=]/u).some((part) => valueLooksSecret(withoutEdges(part))))
  );
}

function maskShapes(name: string, { redact, mask }: MaskTools): string {
  // Whole-word secrets first: a later number mask would break a token apart and leave the rest.
  const words = redact(name)
    .replace(PRIVATE_KEY, mask)
    .replace(JWT, mask)
    .split(' ')
    .map((word) => (holdsSecret(word) ? mask : word));
  const masked = words.join(' ').replace(BEARER, mask).replace(LABELLED, `$1 ${mask}`);
  return (masked.includes('@') ? masked.replace(EMAIL, mask) : masked).replace(LONG_NUMBER, mask);
}

/** At most `max` code points, never splitting a surrogate pair. */
function cutCodePoints(text: string, max: number): string {
  if (text.length <= max) return text;
  let end = 0;
  let count = 0;
  for (const point of text) {
    if (count === max) break;
    end += point.length;
    count += 1;
  }
  return text.slice(0, end);
}

/**
 * A masker for the names of one page. `undefined` means "send no name": it repeats a dropped
 * value, nothing is left of it, or the time budget is spent.
 */
export function createNameMasker(
  droppedValues: Iterable<string>,
  tools: MaskTools,
): (name: string) => string | undefined {
  const repeatsValue = containment(droppedValues);
  const now = tools.now ?? ((): number => performance.now());
  const deadline = now() + MASK_BUDGET_MS;
  const judged = new Map<string, string | undefined>();
  return (raw) => {
    if (judged.has(raw)) return judged.get(raw);
    if (now() > deadline) return undefined;
    const name = collapse(raw);
    const masked =
      name === '' || repeatsValue(name)
        ? ''
        : cutCodePoints(maskShapes(name, tools), MAX_NAME_CODE_POINTS).trim();
    const result = masked === '' ? undefined : masked;
    judged.set(raw, result);
    return result;
  };
}
