// Finds the page outline in Playwright's `error-context.md`. The markdown also carries error text
// and test source, which a test controls, so only a block Playwright itself placed is ever read.
// What is in the block is parsed and masked by the CLI's shared outline builder.
import type { OutlineBlock, OutlineScope } from '@evidgate/cli/shared';

import { stripAnsi } from './errorRedact.js';
import { readErrorIndex } from './failedLocator.js';

const DETAILS = '\n\n# Error details';
const SNAPSHOT = '\n\n# Page snapshot\n\n```yaml\n';
const YAML_OPEN = '\n\n```yaml\n';
const FENCE = '\n```';
/** What Playwright writes after an outline: nothing, the next error, or a next section. */
const FOLLOWERS = ['\n\n```\n', '\n\n# Page snapshot\n', '\n\n# Test source\n'];

/** A locator that entered a frame, as Playwright prints it. */
const FRAME_LOCATOR = /contentFrame\(\)|frameLocator\(/u;
const FRAME_ELEMENT = /^ *- '?iframe(?=$|[ :'])/mu;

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
