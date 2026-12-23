// Secret-shaped text in free-form step sentences, case titles and URL paths. Titles are written
// into the spec and uploaded, so a token must not survive there whether it is quoted, a path
// segment, a query value, URL userinfo or a bare word; the same shape check decides whether a
// URL path may be printed.
import { keyLooksSecret, valueLooksSecret } from '@evidgate/variant';

export const QUOTED_SPAN = /("[^"]*"|“[^”]*”|«[^»]*»|'[^']*')/gu;

const REDACTED = '[redacted]';
const WORD = /\S+/gu;
/** One run between URL separators, with the `=` run that follows it (a query key, or padding). */
const PIECE = /([^\s/?&#=,;()[\]]+)(=*)/gu;
const SEPARATOR = /[\s/?&#=,;()[\]]/u;
const TRAILING_PUNCTUATION = /[.!:]+$/u;
/** Wrapping marks around a word: opening ones, the word, closing ones and sentence punctuation. */
const WRAPPED = /^([`<([“«'"]*)(.*?)([`>)\]”»'".,;:!?]*)$/su;
const USERINFO = /(\b[a-z][a-z0-9+.-]*:\/\/)[^\s/?#@]*@/giu;
const KEY_COLON_VALUE = /^([^:/?&#=\s]+):([^/\s].*)$/su;

function decoded(component: string): string {
  try {
    return decodeURIComponent(component);
  } catch {
    return component;
  }
}

function looksSecret(text: string): boolean {
  return text.length > 0 && (valueLooksSecret(text) || valueLooksSecret(decoded(text)));
}

/** Masks every secret-shaped path segment and query/fragment value of one whitespace-free word. */
function maskPieces(word: string): string {
  let secretKey = false;
  let inValue = false;
  let lastEnd = 0;
  return word.replace(PIECE, (match, piece: string, equals: string, offset: number) => {
    if (offset !== lastEnd) {
      secretKey = false;
      inValue = false;
    }
    lastEnd = offset + match.length;
    const core = piece.replace(TRAILING_PUNCTUATION, '');
    const tail = piece.slice(core.length);
    if (equals === '') {
      const hit = secretKey || looksSecret(core);
      secretKey = false;
      inValue = false;
      return hit && core.length > 0 ? `${REDACTED}${tail}` : match;
    }
    const next = word[lastEnd];
    // Nothing follows the `=` run: it is base64 padding or an empty value, not a key.
    const padding = next === undefined || SEPARATOR.test(next);
    if (inValue || padding) {
      const hit = secretKey || (!keyLooksSecret(core) && looksSecret(`${core}${equals}`));
      if (!hit) return match;
      secretKey = true;
      return `${REDACTED}${tail}${padding ? '' : equals}`;
    }
    secretKey = keyLooksSecret(core);
    inValue = true;
    return match;
  });
}

/** One `key=value` (or bare) query/fragment pair; a value keeps its `/` and `=` whole. */
function maskPair(pair: string): string {
  const eq = pair.indexOf('=');
  if (eq < 0) return looksSecret(pair) ? REDACTED : pair;
  const key = pair.slice(0, eq);
  const value = pair.slice(eq + 1);
  if (value.length === 0) return pair;
  const hit = keyLooksSecret(decoded(key)) || looksSecret(value) || looksSecret(pair);
  return hit ? `${key}=${REDACTED}` : pair;
}

/** `?query` or `#fragment`: pairs are separated only by `&` and `;`. */
function maskSection(section: string): string {
  return (
    section[0] +
    section
      .slice(1)
      .split(/([&;])/u)
      .map(maskPair)
      .join('')
  );
}

/** Everything from the first `?` or `#` of a word: the query, then the fragment. */
function maskParams(rest: string): string {
  const hash = rest[0] === '?' ? rest.indexOf('#') : -1;
  if (hash > 0) return maskSection(rest.slice(0, hash)) + maskSection(rest.slice(hash));
  return maskSection(rest);
}

function maskUrlish(core: string): string {
  const cut = core.search(/[?#]/u);
  if (cut < 0) return maskPieces(core);
  return maskPieces(core.slice(0, cut)) + maskParams(core.slice(cut));
}

function maskWord(word: string): string {
  const [, lead = '', core = '', trail = ''] = WRAPPED.exec(word) ?? [];
  const keyed = KEY_COLON_VALUE.exec(core);
  if (keyed !== null && keyLooksSecret(keyed[1] ?? '')) {
    return `${lead}${keyed[1]}:${REDACTED}${trail}`;
  }
  const whole = looksSecret(core);
  // A leading `/` marks a path, whose secret segment is masked in place.
  if (whole && !core.startsWith('/')) return `${lead}${REDACTED}${trail}`;
  const masked = maskUrlish(core);
  if (masked !== core) return `${lead}${masked}${trail}`;
  return whole ? `${lead}${REDACTED}${trail}` : word;
}

/** Masks every secret-shaped word, URL userinfo, path segment and query/fragment value. */
function maskText(text: string): string {
  return text.replace(USERINFO, `$1${REDACTED}@`).replace(WORD, maskWord);
}

/**
 * True when the text, one of its words, path segments or query/fragment values looks like a
 * secret: the one test for anything that would be printed or emitted (a name, a value, a path).
 */
export function textLooksSecret(text: string): boolean {
  return valueLooksSecret(text) || maskText(text) !== text;
}

function maskQuoted(span: string, secrets: readonly string[]): string {
  const inner = span.slice(1, -1);
  if (inner.length === 0) return span;
  if (secrets.includes(inner) || valueLooksSecret(inner)) return `"${REDACTED}"`;
  const masked = maskText(inner);
  return masked === inner ? span : `${span.slice(0, 1)}${masked}${span.slice(-1)}`;
}

function escapeRegExp(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/gu, '\\$&');
}

/** Listed values are replaced only where they stand alone, never inside another word. */
function maskUnquoted(text: string, secrets: readonly string[]): string {
  let listed = text;
  for (const secret of secrets) {
    if (secret.length === 0) continue;
    const alone = new RegExp(`(?<![\\p{L}\\p{N}])${escapeRegExp(secret)}(?![\\p{L}\\p{N}])`, 'gu');
    listed = listed.replace(alone, REDACTED);
  }
  return maskText(listed);
}

/** Replaces secret-shaped (or listed) values anywhere in emitted step or case text. */
export function maskTitle(text: string, secrets: readonly string[] = []): string {
  let masked = '';
  let from = 0;
  for (const match of text.matchAll(QUOTED_SPAN)) {
    masked += maskUnquoted(text.slice(from, match.index), secrets) + maskQuoted(match[0], secrets);
    from = match.index + match[0].length;
  }
  return masked + maskUnquoted(text.slice(from), secrets);
}
