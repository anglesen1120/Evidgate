// Reads the page outline out of Playwright's `error-context.md` and parses the accessibility YAML
// line by line. The markdown also carries error text and test source, which a test controls, so
// only a block Playwright itself placed is ever read. Anything this parser does not recognise
// answers `undefined`: a layout it guesses at could put a field value where a name goes.
import { stripAnsi } from './errorRedact.js';
import { readErrorIndex } from './failedLocator.js';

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

const DETAILS = '\n\n# Error details';
const SNAPSHOT = '\n\n# Page snapshot\n\n```yaml\n';
const YAML_OPEN = '\n\n```yaml\n';
const FENCE = '\n```';
/** What Playwright writes after an outline: nothing, the next error, or a next section. */
const FOLLOWERS = ['\n\n```\n', '\n\n# Page snapshot\n', '\n\n# Test source\n'];

/** A locator that entered a frame, as Playwright prints it. */
const FRAME_LOCATOR = /contentFrame\(\)|frameLocator\(/u;
const FRAME_ELEMENT = /^ *- '?iframe(?=$|[ :'])/mu;

const ESCAPES: Readonly<Record<string, string>> = {
  '\\': '\\',
  '"': '"',
  b: '\b',
  f: '\f',
  n: '\n',
  r: '\r',
  t: '\t',
};

interface Block {
  readonly body: string;
  /** The offset after the closing fence. */
  readonly end: number;
}

function fenced(markdown: string, start: number): Block | undefined {
  const at = markdown.indexOf(FENCE, start);
  return at < 0 ? undefined : { body: markdown.slice(start, at), end: at + FENCE.length };
}

function followed(
  markdown: string,
  { body, end }: Block,
  scope: OutlineScope,
): OutlineBlock | undefined {
  const known = end === markdown.length || FOLLOWERS.some((next) => markdown.startsWith(next, end));
  return known ? { yaml: body, scope } : undefined;
}

/**
 * The scope of the outline a failed `expect` took. Playwright outlines the whole document only
 * when the element was not found, and says so on the last line of its header, right after the
 * timeout; page text can never stand there. A locator that entered a frame is outlined from the
 * outer document (`describe()` hides that from the header, not from the call log), and a message
 * with a second `Call log:` is not Playwright's layout.
 */
function expectScope(message: string): OutlineScope {
  const [head = '', log, extra] = message.split('\n\nCall log:\n');
  if (log === undefined || extra !== undefined || FRAME_LOCATOR.test(message)) return 'element';
  return /\nTimeout: +\d+ms\nError: element\(s\) not found$/u.test(head) ? 'page' : 'element';
}

/**
 * A `# Page snapshot` is written when the test ends, with the content of frames inlined. With a
 * frame in it, what the failed locator searched cannot be placed.
 */
function endScope(yaml: string, messages: readonly string[]): OutlineScope {
  const framed = FRAME_ELEMENT.test(yaml) || messages.some((text) => FRAME_LOCATOR.test(text));
  return framed ? 'element' : 'page_at_end';
}

/**
 * The outline of one failed attempt, or `undefined`. Playwright writes each error message in its
 * own fence, followed by the outline a failed `expect` took; a failure without one gets a
 * `# Page snapshot` section. The messages are walked by their exact text: a message can hold
 * anything, so nothing is searched for inside one.
 */
export function pageSnapshotBlock(
  markdown: string,
  errorMessages: readonly string[],
): OutlineBlock | undefined {
  const messages = errorMessages.map(stripAnsi).filter((message) => message !== '');
  if (messages.length === 0) {
    const at = markdown.lastIndexOf(SNAPSHOT);
    const block = at < 0 ? undefined : fenced(markdown, at + SNAPSHOT.length);
    return block && followed(markdown, block, endScope(block.body, messages));
  }
  // A later failure's outline is of another moment than the locator `failed_locator` names.
  const readAt = readErrorIndex(messages[0] ?? '', messages.length);
  let at = markdown.indexOf(DETAILS);
  if (at < 0) return undefined;
  at += DETAILS.length;
  let outline: Block | undefined;
  let scope: OutlineScope = 'element';
  for (const [index, message] of messages.entries()) {
    const fence = `\n\n\`\`\`\n${message}\n\`\`\``;
    if (!markdown.startsWith(fence, at)) break;
    at += fence.length;
    if (!markdown.startsWith(YAML_OPEN, at)) continue;
    const block = fenced(markdown, at + YAML_OPEN.length);
    if (block === undefined) return undefined;
    if (outline === undefined) {
      outline = block;
      scope = index === readAt ? expectScope(message) : 'element';
    }
    at = block.end;
  }
  if (outline !== undefined) return followed(markdown, outline, scope);
  if (!markdown.startsWith(SNAPSHOT, at)) return undefined;
  const block = fenced(markdown, at + SNAPSHOT.length);
  return block && followed(markdown, block, endScope(block.body, messages));
}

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
