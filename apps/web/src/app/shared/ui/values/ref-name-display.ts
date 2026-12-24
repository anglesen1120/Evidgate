// Invisible format characters can spoof server-supplied identifiers and labels.
// Display escaped text inside <bdi>; neither defence replaces the other.
// Refuse clipboard originals containing these characters rather than copying invisible changes.

/** Unicode format characters include bidi controls, zero-width joiners and astral tags. */
const FORMAT_CHARACTER = /\p{Cf}/u;

/** Format characters, controls (line breaks among them) and the Unicode line separators. */
const INVISIBLE_CHARACTER = /[\p{Cf}\p{Cc}\u2028\u2029]/u;

function escapeWhere(value: string, hidden: (character: string) => boolean): string {
  let escaped = '';
  // `for … of` walks code points, so a supplementary-plane Cf character (a tag character, for
  // example U+E0001) is one iteration and one token — `String.fromCharCode`/index arithmetic would
  // split its surrogate pair and emit two tokens for one character.
  for (const character of value) {
    escaped += hidden(character)
      ? `⟨U+${(character.codePointAt(0) ?? 0).toString(16).toUpperCase().padStart(4, '0')}⟩`
      : character;
  }
  return escaped;
}

/** Makes every format code point visible; other code points remain unchanged. */
export function escapeFormatChars(value: string): string {
  return escapeWhere(value, (character) => FORMAT_CHARACTER.test(character));
}

/**
 * Makes format characters, controls and line separators visible, for text the viewer approves
 * before it is sent. `keepBreaks` leaves line feeds and tabs to lay the text out.
 */
export function escapeInvisibleChars(value: string, keepBreaks: boolean): string {
  return escapeWhere(
    value,
    (character) =>
      INVISIBLE_CHARACTER.test(character) &&
      !(keepBreaks && (character === '\n' || character === '\t')),
  );
}

/** The same defence applies to server-written labels as to ref names. */
export const escapeFormatLabel = escapeFormatChars;

/** Use the same category for clipboard refusal and visible escaping. */
export function hasFormatChars(value: string): boolean {
  return FORMAT_CHARACTER.test(value);
}
