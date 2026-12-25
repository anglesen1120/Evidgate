// The layout the outline is read from is whatever the installed Playwright writes, so these specs
// build the markdown with Playwright's own writer: a release that moves the outline fails here
// instead of silently sending nothing.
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
  );
}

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
