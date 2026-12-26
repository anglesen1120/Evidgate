// Parses the accessibility YAML Playwright prints for a page (an `error-context.md` block or
// `ariaSnapshot()`) line by line. Anything this parser does not recognise answers `undefined`: a
// layout it guesses at could put a field value where a name goes.

/** One element or text line of the outline, in document order. */
export interface OutlineLine {
  readonly depth: number;
  /** The ARIA role; `text` for a `- text:` line. */
  readonly role: string;
  readonly name?: string | undefined;
  readonly attributes: readonly string[];
  /** The inline value of an element, or the content of a text line. */
  readonly value?: string | undefined;
}

/**
 * `page`: the whole document the failed locator searched (the main frame, or that frame for a
 * Frame object), never "the top page", taken at the failure. `page_at_end`: the whole main
 * document of a page, written when the test ended. `element`: anything else.
 */
export type OutlineScope = 'page' | 'page_at_end' | 'element';

export interface OutlineBlock {
  readonly yaml: string;
  readonly scope: OutlineScope;
}

const ESCAPES: Readonly<Record<string, string>> = {
  '\\': '\\',
  '"': '"',
  b: '\b',
  f: '\f',
  n: '\n',
  r: '\r',
  t: '\t',
};

/** Every element and text line of the block, or `undefined` for a layout that is not known. */
export function parseOutline(yaml: string): OutlineLine[] | undefined {
  const lines: OutlineLine[] = [];
  // The deepest level the next line may take: one below the last element that opened a block.
  let open = 0;
  for (const raw of yaml.split('\n')) {
    let spaces = 0;
    while (raw.charCodeAt(spaces) === 32) spaces += 1;
    const depth = spaces / 2;
    if (!Number.isInteger(depth) || depth > open || !raw.startsWith('- ', spaces)) return undefined;
    const body = raw.slice(spaces + 2);
    open = depth;
    if (body.startsWith('/')) {
      // An address or a placeholder: never read, never sent.
      if (!/^\/(?:url|placeholder|baseURI): /u.test(body)) return undefined;
      continue;
    }
    if (body.startsWith('text: ')) {
      const value = readValue(body.slice(6));
      if (value === undefined) return undefined;
      lines.push({ depth, role: 'text', attributes: [], value });
      continue;
    }
    const element = readElement(body);
    if (element === undefined) return undefined;
    const { children, ...line } = element;
    lines.push({ depth, ...line });
    if (children) open = depth + 1;
  }
  return lines;
}

interface Key {
  readonly role: string;
  readonly name?: string | undefined;
  readonly attributes: readonly string[];
  /** Where the key ends in the text it was read from. */
  readonly end: number;
}

type Element = Omit<OutlineLine, 'depth'> & { readonly children: boolean };

/** `key`, `key:` or `key: value`; the whole key is single-quoted when YAML needs it. */
function readElement(body: string): Element | undefined {
  if (!body.startsWith("'")) {
    const key = readKey(body);
    return key === undefined ? undefined : withSuffix(key, body.slice(key.end));
  }
  let at = 1;
  for (;;) {
    at = body.indexOf("'", at);
    if (at < 0) return undefined;
    if (body[at + 1] !== "'") break;
    at += 2;
  }
  const text = body.slice(1, at).replaceAll("''", "'");
  const key = readKey(text);
  return key?.end === text.length ? withSuffix(key, body.slice(at + 1)) : undefined;
}

/** `role`, an optional JSON-quoted name, then bracketed attributes. */
function readKey(text: string): Key | undefined {
  const role = /^[a-z]+/u.exec(text)?.[0];
  if (role === undefined || role === 'text') return undefined;
  let end = role.length;
  let name: string | undefined;
  if (text.startsWith(' "', end)) {
    let close = end + 2;
    while (close < text.length && text[close] !== '"') close += text[close] === '\\' ? 2 : 1;
    name = jsonString(text.slice(end + 1, close + 1));
    if (name === undefined) return undefined;
    end = close + 1;
  }
  const attributes: string[] = [];
  while (text.startsWith(' [', end)) {
    const close = text.indexOf(']', end + 2);
    if (close < 0) return undefined;
    attributes.push(text.slice(end + 2, close));
    end = close + 1;
  }
  return { role, name, attributes, end };
}

function withSuffix(key: Key, suffix: string): Element | undefined {
  const { role, name, attributes } = key;
  if (suffix === '' || suffix === ':') {
    return { role, name, attributes, children: suffix === ':' };
  }
  if (!suffix.startsWith(': ')) return undefined;
  const value = readValue(suffix.slice(2));
  return value === undefined ? undefined : { role, name, attributes, value, children: false };
}

function jsonString(quoted: string): string | undefined {
  try {
    const parsed: unknown = JSON.parse(quoted);
    return typeof parsed === 'string' ? parsed : undefined;
  } catch {
    return undefined;
  }
}

/** A plain scalar as it is, or a double-quoted one with Playwright's escapes undone. */
function readValue(text: string): string | undefined {
  if (!text.startsWith('"')) return text === '' ? undefined : text;
  if (text.length < 2 || !text.endsWith('"')) return undefined;
  let known = true;
  const value = text
    .slice(1, -1)
    .replace(/\\x([0-9a-fA-F]{2})|\\(.)|\\$|"/gu, (match, hex?: string, char?: string) => {
      if (hex !== undefined) return String.fromCharCode(Number.parseInt(hex, 16));
      const plain = char !== undefined && Object.hasOwn(ESCAPES, char) ? ESCAPES[char] : undefined;
      if (plain === undefined) known = false;
      return plain ?? match;
    });
  return known ? value : undefined;
}
