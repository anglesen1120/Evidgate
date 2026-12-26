// The file step of an `a11y_snapshot` attachment: read Playwright's `error-context.md`, write the
// masked document next to it (inside the allow-listed output directory) and hand that file to the
// upload. The markdown itself is never uploaded.
import { rm, writeFile } from 'node:fs/promises';
import { basename, dirname, extname, join } from 'node:path';

import { pageSnapshotBlock } from './ariaOutline.js';
import type { CliSharedModule } from './attachTypes.js';

/** A larger markdown file is not read and nothing is sent for it. */
export const MAX_ERROR_CONTEXT_BYTES = 8 * 1024 * 1024;

/**
 * Answers the written document, or `undefined` for no outline. Never throws: an older
 * Playwright or an unknown layout must not turn into an error of the test run.
 */
export async function writePageOutline(
  markdownPath: string,
  errorTexts: readonly string[],
  importShared: () => Promise<CliSharedModule>,
): Promise<{ readonly realPath: string; readonly size: number } | undefined> {
  try {
    const cli = await importShared();
    const read = await cli.readFileBounded(markdownPath, MAX_ERROR_CONTEXT_BYTES, {
      noFollow: true,
    });
    if (!read.ok) return undefined;
    const block = pageSnapshotBlock(Buffer.from(read.bytes).toString('utf8'), errorTexts);
    if (block === undefined) return undefined;
    const document = cli.outlineDocument(block, {
      redact: cli.redact,
      canonicalize: cli.canonicalizeJson,
      mask: cli.redacted,
    });
    if (document === undefined) return undefined;
    const name = `${basename(markdownPath, extname(markdownPath))}.a11y-snapshot.json`;
    const realPath = join(dirname(markdownPath), name);
    const bytes = Buffer.from(document, 'utf8');
    // Removed and created anew: a link planted at this name must not be written through.
    await rm(realPath, { force: true });
    await writeFile(realPath, bytes, { flag: 'wx' });
    return { realPath, size: bytes.length };
  } catch {
    return undefined;
  }
}
