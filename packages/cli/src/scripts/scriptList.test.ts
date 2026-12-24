// The committed script list: a closed shape that round-trips in a fixed order and refuses a
// path, an unknown member, a duplicate or too many entries before anything reads it.
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { CliError } from '../errors.js';

import {
  maxListedScripts,
  parseScriptList,
  readScriptList,
  scriptFileName,
  scriptListName,
  serializeScriptList,
} from './scriptList.js';

const low = '0198a000-0000-7000-8000-000000000001';
const high = '0198a000-0000-7000-8000-000000000002';
const hash = `sha256:${'ab'.repeat(32)}`;

function listDocument(scripts: unknown[]): string {
  return JSON.stringify({ version: 1, scripts });
}

function refusal(text: string): CliError {
  try {
    parseScriptList(text);
  } catch (error) {
    if (error instanceof CliError) return error;
    throw error;
  }
  throw new Error('expected the list to be refused');
}

describe('script list', () => {
  let dir: string;

  beforeEach(async () => {
    dir = await mkdtemp(join(tmpdir(), 'evidgate-script-list-'));
  });

  afterEach(async () => {
    await rm(dir, { recursive: true, force: true });
  });

  it('serializes in script id order and parses back to the same entries', () => {
    const text = serializeScriptList([
      { scriptId: high, contentHash: hash },
      { scriptId: low, contentHash: hash },
    ]);
    expect(text.indexOf(low)).toBeLessThan(text.indexOf(high));
    expect(text.endsWith('\n')).toBe(true);
    expect(parseScriptList(text)).toEqual([
      { scriptId: low, contentHash: hash },
      { scriptId: high, contentHash: hash },
    ]);
    expect(parseScriptList(text)).toEqual(
      parseScriptList(serializeScriptList(parseScriptList(text))),
    );
  });

  it('refuses an unknown member, a path in file, a duplicate and more than the cap', () => {
    const entry = { script_id: low, file: scriptFileName(low), content_hash: hash };
    const refused = [
      listDocument([{ ...entry, extra: true }]),
      listDocument([{ ...entry, file: `../${scriptFileName(low)}` }]),
      listDocument([{ script_id: low, file: 'other.spec.ts', content_hash: hash }]),
      listDocument([entry, entry]),
      listDocument([{ ...entry, content_hash: 'sha256:abc' }]),
      listDocument(
        Array.from({ length: maxListedScripts + 1 }, (_, index) => ({
          script_id: `${low.slice(0, 24)}${String(index).padStart(12, '0')}`,
          file: `${low.slice(0, 24)}${String(index).padStart(12, '0')}.spec.ts`,
          content_hash: hash,
        })),
      ),
      JSON.stringify({ version: 2, scripts: [] }),
      'not json',
    ];
    for (const text of refused) {
      expect(refusal(text).code, text.slice(0, 80)).toBe('script_list_invalid');
    }
    expect(parseScriptList(listDocument([entry]))).toHaveLength(1);
  });

  it('reads the list of a directory and returns undefined when absent, refusing a bad one', async () => {
    expect(await readScriptList(dir)).toBeUndefined();
    await writeFile(
      join(dir, scriptListName),
      serializeScriptList([{ scriptId: low, contentHash: hash }]),
    );
    expect(await readScriptList(dir)).toEqual({
      text: serializeScriptList([{ scriptId: low, contentHash: hash }]),
      scripts: [{ scriptId: low, contentHash: hash }],
    });
    await writeFile(join(dir, scriptListName), '{"version":1}');
    await expect(readScriptList(dir)).rejects.toMatchObject({ code: 'script_list_invalid' });
  });
});
