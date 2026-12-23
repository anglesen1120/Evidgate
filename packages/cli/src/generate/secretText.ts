// Secret-shaped text in free-form step sentences, case titles and URL paths. Titles are written
// into the spec and uploaded, so a token must not survive there whether it is quoted, a path
// segment or a query value; the same shape check decides whether a URL path may be printed.
import { keyLooksSecret, valueLooksSecret } from '@evidgate/variant';

export const QUOTED_SPAN = /("[^"]*"|“[^”]*”|«[^»]*»|'[^']*')/gu;

const REDACTED = '[redacted]';
/** Whitespace, or one run between URL separators with a trailing `=` marking a query key. */
const PIECE = /(\s+)|([^\s/?&#=,;()[\]]+)(=?)/gu;
const TRAILING_PUNCTUATION = /[.!:]+$/u;

function decoded(component: string): string {
  try {
    return decodeURIComponent(component);
  } catch {
    return component;
  }
}

/** Masks every secret-shaped word, path segment and query/fragment value of unquoted text. */
function maskPieces(text: string): string {
  let secretKey = false;
  return text.replace(PIECE, (match, space: string | undefined, piece: string, equals: string) => {
    if (space !== undefined) {
      secretKey = false;
      return match;
    }
    if (equals === '=') {
      secretKey = keyLooksSecret(piece);
      return match;
    }
    const core = piece.replace(TRAILING_PUNCTUATION, '');
    const hit = core.length > 0 && (secretKey || valueLooksSecret(decoded(core)));
    secretKey = false;
    return hit ? `${REDACTED}${piece.slice(core.length)}` : match;
  });
}

/** True when the path, one of its segments, or a query/fragment value looks like a secret. */
export function pathLooksSecret(path: string): boolean {
  return valueLooksSecret(path) || maskPieces(path) !== path;
}

function maskQuoted(span: string, secrets: readonly string[]): string {
  const inner = span.slice(1, -1);
  if (inner.length === 0) return span;
  if (secrets.includes(inner) || valueLooksSecret(inner)) return `"${REDACTED}"`;
  const masked = maskPieces(inner);
  return masked === inner ? span : `${span.slice(0, 1)}${masked}${span.slice(-1)}`;
}

/** Replaces secret-shaped (or listed) values anywhere in emitted step or case text. */
export function maskTitle(text: string, secrets: readonly string[] = []): string {
  let masked = '';
  let from = 0;
  for (const match of text.matchAll(QUOTED_SPAN)) {
    masked += maskPieces(text.slice(from, match.index)) + maskQuoted(match[0], secrets);
    from = match.index + match[0].length;
  }
  return masked + maskPieces(text.slice(from));
}
