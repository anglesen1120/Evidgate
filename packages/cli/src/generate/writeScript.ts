// Writes the generated spec under the resolved `--out` directory. The file name comes only
// from the script id, and the atomic replace swaps a symlink at that name instead of writing
// through it, so a planted link cannot redirect the output outside the chosen directory.
import { lstat, realpath } from 'node:fs/promises';
import { join } from 'node:path';

import { CliError } from '../errors.js';
import { writePrivateFileAtomic } from '../writePrivateFile.js';

const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

/**
 * Resolves `outDir` to its real directory (a symlinked `--out` is followed once to the real
 * directory it names), then atomically writes `<scriptId>.spec.ts` inside it. Returns the
 * real file path; every failure is `write_failed` with a fixed message, never the path.
 */
export async function writeGeneratedScript(
  outDir: string,
  scriptId: string,
  content: string,
): Promise<string> {
  if (!uuidPattern.test(scriptId)) {
    throw new CliError('the generated script id is not a UUID', { code: 'write_failed' });
  }
  let directory: string;
  try {
    directory = await realpath(outDir);
    if (!(await lstat(directory)).isDirectory()) {
      throw new Error('not a directory');
    }
  } catch {
    throw new CliError('--out must name an existing directory', { code: 'write_failed' });
  }
  const file = join(directory, `${scriptId}.spec.ts`);
  try {
    await writePrivateFileAtomic(file, content);
  } catch {
    throw new CliError('cannot write the generated script file', { code: 'write_failed' });
  }
  return file;
}
