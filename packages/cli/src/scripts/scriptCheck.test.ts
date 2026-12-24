// `checkScriptsDir`: every listed file must hash to its listed value, and a file carrying a
// marker the list does not name is refused. Each problem has its own code and file name.
import { chmod, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { CliError } from '../errors.js';
import { contentHashOf } from '../generate/scriptId.js';

import { checkScriptsDir } from './scriptCheck.js';
import { scriptFileName, scriptListName, serializeScriptList } from './scriptList.js';

const id = '0198a000-0000-7000-8000-000000000011';
const other = '0198a000-0000-7000-8000-000000000012';

function scriptText(scriptId: string, body = 'it("runs", () => {});\n'): string {
  return `// evidgate.script: ${scriptId}\n${body}`;
}

async function refusal(dir: string): Promise<CliError> {
  try {
    await checkScriptsDir(dir);
  } catch (error) {
    if (error instanceof CliError) return error;
    throw error;
  }
  throw new Error('expected the directory to be refused');
}

describe('checkScriptsDir', () => {
  let dir: string;
  let text: string;

  beforeEach(async () => {
    dir = await mkdtemp(join(tmpdir(), 'evidgate-script-check-'));
    text = scriptText(id);
    await writeFile(join(dir, scriptFileName(id)), text);
    await writeFile(
      join(dir, scriptListName),
      serializeScriptList([{ scriptId: id, contentHash: contentHashOf(text) }]),
    );
  });

  afterEach(async () => {
    await rm(dir, { recursive: true, force: true });
  });

  it('returns the listed scripts when every file matches and no marker is unlisted', async () => {
    expect(await checkScriptsDir(dir)).toEqual([
      { scriptId: id, contentHash: contentHashOf(text) },
    ]);
  });

  it('names a changed byte, a CRLF copy and a missing file each with its own code', async () => {
    await writeFile(join(dir, scriptFileName(id)), scriptText(id, 'it("changed", () => {});\n'));
    expect((await refusal(dir)).code).toBe('script_changed');

    await writeFile(join(dir, scriptFileName(id)), text.replaceAll('\n', '\r\n'));
    expect((await refusal(dir)).code).toBe('script_line_endings');

    await rm(join(dir, scriptFileName(id)));
    expect((await refusal(dir)).code).toBe('script_missing');

    await writeFile(join(dir, scriptFileName(id)), text);
    expect(await checkScriptsDir(dir)).toHaveLength(1);
  });

  it('refuses a script file carrying a marker the list does not name', async () => {
    await writeFile(join(dir, scriptFileName(other)), scriptText(other));
    const error = await refusal(dir);
    expect(error.code).toBe('script_unlisted');
    expect(error.message).toContain(scriptFileName(other));

    await rm(join(dir, scriptFileName(other)));
    await writeFile(join(dir, 'plain.spec.ts'), 'it("no marker", () => {});\n');
    expect(await checkScriptsDir(dir)).toHaveLength(1);
  });

  it.skipIf(process.platform === 'win32' || process.getuid?.() === 0)(
    'names an unreadable unlisted file without printing its directory',
    async () => {
      const locked = join(dir, 'locked.spec.ts');
      await writeFile(locked, scriptText(other));
      await chmod(locked, 0o000);

      const error = await refusal(dir);

      expect(error.code).toBe('script_unreadable');
      expect(error.message).toBe('locked.spec.ts cannot be read');
    },
  );

  it('refuses a directory with no list', async () => {
    const empty = await mkdtemp(join(tmpdir(), 'evidgate-script-check-empty-'));
    try {
      expect((await refusal(empty)).code).toBe('script_list_invalid');
    } finally {
      await rm(empty, { recursive: true, force: true });
    }
  });
});
