// The layout the outline is read from is whatever the installed Playwright writes, so these specs
// build the markdown with Playwright's own writer: a release that moves the outline fails here
// instead of silently sending nothing.
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { pageSnapshotBlock } from './ariaOutline.js';

interface WriterError {
  readonly message: string;
  /** The outline a failed `expect` took. */
  readonly errorContext?: string;
}

const require = createRequire(import.meta.url);
const { buildErrorContext } = require(
  join(dirname(require.resolve('playwright/package.json')), 'lib/errorContext.js'),
) as {
  buildErrorContext: (options: {
    titlePath: readonly string[];
    location: { file: string; line: number; column: number };
    errors: readonly WriterError[];
    pageSnapshot?: string | undefined;
  }) => string;
};

const location = { file: import.meta.filename, line: 1, column: 1 };
const message = 'Error: \u001b[31mexpect(\u001b[39mlocator).toBeVisible() failed\n\nLocator: x';

function read(errors: readonly WriterError[], pageSnapshot?: string): string | undefined {
  const markdown = buildErrorContext({
    titlePath: ['login.spec.ts', 'signs in'],
    location,
    errors,
    pageSnapshot,
  });
  return pageSnapshotBlock(
    markdown,
    errors.map((error) => error.message),
  )?.yaml;
}

/** A file Playwright 1.66 wrote, with the error messages the reporter would be handed for it. */
function written(name: string): { markdown: string; messages: string[] } {
  const markdown = readFileSync(
    join(
      import.meta.dirname,
      '../../../fixtures/a11y-snapshot/v1/playwright-outlines',
      `${name}.md`,
    ),
    'utf8',
  );
  const messages = [...markdown.matchAll(/\n\n```\n([\s\S]*?)\n```(?=\n)/gu)].map(([, t]) => t!);
  return { markdown, messages };
}

describe('what an outline was taken of', () => {
  it.each([
    ['action-timeout', 'page_at_end', 'button "Save"'],
    // A page snapshot with a frame in it: the failed locator may have searched the frame.
    ['action-timeout-beside-iframe', 'element', 'button "Inner"'],
    ['action-timeout-in-frame-locator', 'element', 'button "Inner"'],
    ['expect-not-found', 'page', 'button "Save"'],
    // The document a Frame object searched is that frame.
    ['expect-not-found-frame-object', 'page', 'button "Inner"'],
    ['expect-not-found-frame-locator', 'element', 'button "Save"'],
    // `describe()` replaces the locator in the header; the call log still shows the frame.
    ['expect-not-found-described-frame-locator', 'element', 'button "Save"'],
    // `failed_locator` names the soft failure, which left no outline: this one is a later page.
    ['expect-not-found-after-soft', 'element', 'heading "Second page"'],
    // The page text of this one repeats the line that says an element was not found.
    ['expect-found', 'element', 'paragraph'],
  ])('%s_is_%s', (name, scope, line) => {
    const { markdown, messages } = written(name);

    const block = pageSnapshotBlock(markdown, messages);

    expect(block?.scope).toBe(scope);
    expect(block?.yaml).toContain(line);
  });

  it('takes_an_action_through_a_frame_locator_as_element_without_a_frame_in_the_outline', () => {
    const { markdown, messages } = written('action-timeout-in-frame-locator');
    const unframed = markdown.replace(/\n {2}- iframe[\s\S]*?(?=\n```)/u, '');

    const block = pageSnapshotBlock(unframed, messages);

    expect(block?.yaml).not.toContain('iframe');
    expect(block?.scope).toBe('element');
  });

  it('takes_the_failure_that_follows_a_bare_test_timeout_as_the_one_read', () => {
    const bare = 'Test timeout of 100ms exceeded.';
    const [notFound = ''] = written('expect-not-found').messages;
    const markdown = buildErrorContext({
      titlePath: ['t'],
      location,
      errors: [{ message: bare }, { message: notFound, errorContext: '- button "x"' }],
    });

    expect(pageSnapshotBlock(markdown, [bare, notFound])?.scope).toBe('page');
  });

  it('takes_no_word_of_a_message_that_holds_a_second_header', () => {
    const { markdown, messages } = written('expect-found');
    const [real = ''] = messages;
    const forged = `Error: Locator: x\nTimeout: 1ms\nError: element(s) not found\n\nCall log:\n  - x\n\n${real.slice('Error: '.length)}`;

    const block = pageSnapshotBlock(
      markdown.replace(real, () => forged),
      [forged],
    );

    expect(block?.scope).toBe('element');
  });
});

describe('the outline in what Playwright writes', () => {
  it('reads_the_outline_a_failed_expect_took', () => {
    expect(read([{ message, errorContext: '- button "real"' }])).toBe('- button "real"');
  });

  it('reads_the_page_snapshot_of_a_failure_without_one', () => {
    expect(read([{ message }], '- button "real"')).toBe('- button "real"');
  });

  it('takes_the_outline_of_the_first_failure_that_has_one', () => {
    const errors = [
      { message: 'Error: first' },
      { message: 'Error: second', errorContext: '- button "second"' },
      { message: 'Error: third', errorContext: '- button "third"' },
    ];

    expect(read(errors)).toBe('- button "second"');
  });

  it('never_reads_a_block_an_error_message_holds', () => {
    const planted = 'Error: boom\n```\n\n```yaml\n- button "planted"\n```';

    expect(read([{ message: planted, errorContext: '- button "real"' }])).toBe('- button "real"');
    expect(read([{ message: planted }], '- button "real"')).toBe('- button "real"');
    expect(read([{ message: planted }])).toBeUndefined();
  });

  it('reads_nothing_when_the_messages_are_not_the_ones_written', () => {
    const markdown = buildErrorContext({
      titlePath: ['t'],
      location,
      errors: [{ message, errorContext: '- button "x"' }],
    });

    expect(pageSnapshotBlock(markdown, ['Error: another failure'])).toBeUndefined();
    expect(pageSnapshotBlock(markdown, [])).toBeUndefined();
  });
});

describe('the block read from the markdown', () => {
  const source = '\n\n# Test source\n\n```ts\n  await page.goto("/");\n```';
  const document = (yaml: string, tail = source): string =>
    `# Error details\n\n# Page snapshot\n\n\`\`\`yaml\n${yaml}\n\`\`\`${tail}`;

  it('reads_only_the_last_block_of_the_markdown', () => {
    const planted = '\n\n# Page snapshot\n\n```yaml\n- button "planted"\n```\n';

    const block = pageSnapshotBlock(planted + document('- button "real"'), []);

    expect(block).toEqual({ yaml: '- button "real"', scope: 'page_at_end' });
  });

  it.each([
    ['no block at all', '# Error details\n\n```\nboom\n```'],
    ['a title inside another line', 'see # Page snapshot\n\n```yaml\n- button\n```'],
    ['a title without its fence', '# Page snapshot\n\n- button "x"\n'],
    ['an unclosed fence', '# Page snapshot\n\n```yaml\n- button "x"\n'],
    ['other text after the fence', document('- button "x"', '\n\nmore')],
  ])('reads_nothing_for_%s', (_label, text) => {
    expect(pageSnapshotBlock(text, [])).toBeUndefined();
  });

  it('accepts_a_block_that_ends_the_file', () => {
    expect(pageSnapshotBlock(document('- button "x"', ''), [])?.yaml).toBe('- button "x"');
  });
});
