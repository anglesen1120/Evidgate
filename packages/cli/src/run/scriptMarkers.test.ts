import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { captureCliError, captureCliErrorAsync } from '../commands/cliSpec.testing.js';
import { readScriptMarker, scriptMarkerLines, selectScriptFiles } from './scriptMarkers.js';

const idA = '11111111-1111-4111-8111-111111111111';
const idB = '22222222-2222-4222-8222-222222222222';
const idC = '33333333-3333-4333-8333-333333333333';
const mark = (id: string): string => `// evidgate.script: ${id}`;
const filler = (count: number): string[] => Array.from({ length: count }, () => '// filler');

describe('readScriptMarker', () => {
  it('ReadScriptMarker_MarkerOnTheFirstLine_ReturnsTheId', () => {
    expect(readScriptMarker(`${mark(idA)}\nimport x;\n`, 'a.spec.ts')).toBe(idA);
  });

  it('ReadScriptMarker_UpperCaseIdBomCrLfAndTrailingBlanks_IsLowerCased', () => {
    const head = `\uFEFF// evidgate.script: ${idA.toUpperCase()} \t\r\nimport x;\r\n`;

    expect(readScriptMarker(head, 'a.spec.ts')).toBe(idA);
  });

  it('ReadScriptMarker_MarkerOnTheLastCountedLine_IsFound', () => {
    const head = [...filler(scriptMarkerLines - 1), mark(idA)].join('\n');

    expect(readScriptMarker(head, 'a.spec.ts')).toBe(idA);
  });

  it('ReadScriptMarker_MarkerOnTheFirstLineAfterTheWindow_IsIgnored', () => {
    const head = [...filler(scriptMarkerLines), mark(idA)].join('\n');

    expect(readScriptMarker(head, 'a.spec.ts')).toBeUndefined();
  });

  it('ReadScriptMarker_SecondMarkerBeyondTheWindow_DoesNotCount', () => {
    const head = [mark(idA), ...filler(scriptMarkerLines), mark(idB)].join('\n');

    expect(readScriptMarker(head, 'a.spec.ts')).toBe(idA);
  });

  it.each([
    [`//evidgate.script: ${idA}`],
    [`// Evidgate.Script: ${idA}`],
    [`//  evidgate.script: ${idA}`],
    [`// evidgate.script:${idA}`],
    [` // evidgate.script: ${idA}`],
    [`/* evidgate.script: ${idA} */`],
    [`// evidgate.script: ${idA} trailing`],
    [`// evidgate.script: ${idA.slice(1)}`],
    [`const s = '// evidgate.script: ${idA}';`],
  ])('ReadScriptMarker_OtherSpelling_%s_IsNotAMarker', (line) => {
    expect(readScriptMarker(`${line}\n`, 'a.spec.ts')).toBeUndefined();
  });

  it.each([[`${mark(idA)}\n${mark(idB)}`], [`${mark(idA)}\nimport x;\n${mark(idA)}`]])(
    'ReadScriptMarker_TwoMarkersInOneFile_RefusesNamingTheFile',
    (head) => {
      const error = captureCliError(() => readScriptMarker(head, 'tests/a.spec.ts'));

      expect(error.code).toBe('script_not_selected');
      expect(error.message).toContain('tests/a.spec.ts');
    },
  );
});

describe('selectScriptFiles', () => {
  let root: string;

  beforeEach(async () => {
    root = await mkdtemp(join(tmpdir(), 'evidgate-markers-'));
  });

  afterEach(async () => {
    await rm(root, { recursive: true, force: true });
  });

  async function write(name: string, text: string): Promise<string> {
    const path = join(root, name);
    await writeFile(path, text);
    return path;
  }

  it('SelectScriptFiles_EveryIdMatchesOneFile_ReturnsThoseFilesOnly', async () => {
    const a = await write('a.spec.ts', `${mark(idA)}\n`);
    const b = await write('b.spec.ts', `${mark(idB)}\n`);
    const other = await write('c.spec.ts', `${mark(idC)}\n`);
    const plain = await write('d.spec.ts', 'import x;\n');

    const files = await selectScriptFiles([a, b, other, plain], [idA, idB.toUpperCase()], 'cfg');

    expect(files).toEqual([a, b]);
  });

  it('SelectScriptFiles_IdWithNoFile_RefusesNamingTheIdAndConfig', async () => {
    const a = await write('a.spec.ts', `${mark(idA)}\n`);

    const error = await captureCliErrorAsync(() =>
      selectScriptFiles([a], [idA, idB], 'pw.config.ts'),
    );

    expect(error.code).toBe('script_not_selected');
    expect(error.message).toContain(idB);
    expect(error.message).toContain('pw.config.ts');
    expect(error.message).not.toContain(idA);
  });

  it('SelectScriptFiles_MarkerBelowTheWindow_CountsAsUnmatched', async () => {
    const late = await write('late.spec.ts', [...filler(scriptMarkerLines), mark(idA)].join('\n'));

    const error = await captureCliErrorAsync(() => selectScriptFiles([late], [idA], 'cfg'));

    expect(error.code).toBe('script_not_selected');
  });

  it('SelectScriptFiles_SameWantedIdInTwoFiles_RefusesNamingBoth', async () => {
    const a = await write('a.spec.ts', `${mark(idA)}\n`);
    const copy = await write('copy.spec.ts', `${mark(idA)}\n`);

    const error = await captureCliErrorAsync(() => selectScriptFiles([a, copy], [idA], 'cfg'));

    expect(error.code).toBe('script_not_selected');
    expect(error.message).toContain(a);
    expect(error.message).toContain(copy);
  });

  it('SelectScriptFiles_SameUnwantedIdInTwoFiles_IsNotAnError', async () => {
    const a = await write('a.spec.ts', `${mark(idA)}\n`);
    const b = await write('b.spec.ts', `${mark(idB)}\n`);
    const copy = await write('copy.spec.ts', `${mark(idB)}\n`);

    expect(await selectScriptFiles([a, b, copy], [idA], 'cfg')).toEqual([a]);
  });

  it('SelectScriptFiles_FileWithTwoMarkers_RefusesEvenForAnotherId', async () => {
    const both = await write('both.spec.ts', `${mark(idA)}\n${mark(idB)}\n`);

    const error = await captureCliErrorAsync(() => selectScriptFiles([both], [idC], 'cfg'));

    expect(error.code).toBe('script_not_selected');
    expect(error.message).toContain(both);
  });
});
