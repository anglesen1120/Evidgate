// What a local run states about the scripts it executes: the pins sent with the create, the
// draft line, the second judgement before Playwright starts, and the 200-script cap.
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, describe, expect, it } from 'vitest';
import { contentHashOf } from '@evidgate/healing-validator/script-text';

import { captureCliErrorAsync } from '../commands/cliSpec.testing.js';
import { scriptFileName, scriptListName, serializeScriptList } from '../scripts/scriptList.js';

import { pinRunScripts, requireSentPins, samePins } from './runPins.js';

const dirs: string[] = [];

async function newDir(): Promise<string> {
  const dir = await mkdtemp(join(tmpdir(), 'evidgate-pins-'));
  dirs.push(dir);
  return dir;
}

function scriptId(n: number): string {
  return `33333333-3333-4333-8333-${String(n).padStart(12, '0')}`;
}

function scriptText(id: string): string {
  return `// evidgate.script: ${id}\nexport const value = 1;\n`;
}

async function listedDir(
  scripts: readonly { readonly id: string; readonly text: string }[],
): Promise<string> {
  const dir = await newDir();
  await writeFile(
    join(dir, scriptListName),
    serializeScriptList(
      scripts.map((script) => ({ scriptId: script.id, contentHash: contentHashOf(script.text) })),
    ),
  );
  for (const script of scripts) {
    await writeFile(join(dir, scriptFileName(script.id)), script.text);
  }
  return dir;
}

afterEach(async () => {
  await Promise.all(dirs.splice(0).map((dir) => rm(dir, { recursive: true, force: true })));
});

describe('pinRunScripts', () => {
  it('PinRunScripts_ListedAndEqual_ReturnsThePinAndNoLine', async () => {
    const id = scriptId(1);
    const text = scriptText(id);
    const dir = await listedDir([{ id, text }]);
    const lines: string[] = [];

    const pins = await pinRunScripts([join(dir, scriptFileName(id))], dir, (line) => {
      lines.push(line);
    });

    expect(pins).toEqual([{ script_id: id, content_hash: contentHashOf(text) }]);
    expect(lines).toEqual([]);
  });

  it('PinRunScripts_ListedAndChanged_RefusesScriptChangedWithoutLeakingTheFile', async () => {
    const id = scriptId(1);
    const approved = scriptText(id);
    const dir = await listedDir([{ id, text: approved }]);
    const file = join(dir, scriptFileName(id));
    const lines: string[] = [];

    // Positive control: the unchanged text pins before the edit.
    await expect(pinRunScripts([file], dir, (line) => lines.push(line))).resolves.toHaveLength(1);

    const changed = `${approved}// local secret edit\n`;
    await writeFile(file, changed);
    const error = await captureCliErrorAsync(() => pinRunScripts([file], dir, () => undefined));

    expect(error.code).toBe('script_changed');
    expect(error.message).toContain(scriptFileName(id));
    expect(error.message).not.toContain(dir);
    expect(error.message).not.toContain('local secret edit');
    expect(error.details?.join(' ')).not.toContain(contentHashOf(approved));
    expect(lines).toEqual([]);
  });

  it('PinRunScripts_UnlistedMarker_PutsOneLinePerDraftOnStderrOnce', async () => {
    const draftId = scriptId(9);
    const dir = await newDir();
    const draft = join(dir, 'draft.spec.mjs');
    await writeFile(draft, scriptText(draftId));
    const lines: string[] = [];

    const pins = await pinRunScripts([draft, draft], dir, (line) => lines.push(line));

    expect(pins).toEqual([]);
    expect(lines).toEqual([
      'evidgate: draft.spec.mjs is not an approved script; it runs without a pin\n',
    ]);
  });

  it('PinRunScripts_DraftNameWithANewline_IsEscapedOntoOneLine', async () => {
    const dir = await newDir();
    const draft = join(dir, 'a\n::error::x.spec.mjs');
    await writeFile(draft, scriptText(scriptId(9)));
    const lines: string[] = [];

    await pinRunScripts([draft], dir, (line) => lines.push(line));

    expect(lines).toEqual([
      'evidgate: a\\u000a::error::x.spec.mjs is not an approved script; it runs without a pin\n',
    ]);
  });

  it('PinRunScripts_TwoListsDisagreeOnOneScript_RefusesScriptChanged', async () => {
    const id = scriptId(1);
    const approved = await listedDir([{ id, text: scriptText(id) }]);
    const other = await listedDir([{ id, text: `${scriptText(id)}// edited\n` }]);
    const files = [approved, other].map((dir) => join(dir, scriptFileName(id)));

    const error = await captureCliErrorAsync(() => pinRunScripts(files, approved, () => {}));

    expect(error.code).toBe('script_changed');
  });

  it('PinRunScripts_PlainFileWithoutMarker_StaysSilentAndUnpinned', async () => {
    const dir = await newDir();
    const plain = join(dir, 'plain.spec.mjs');
    await writeFile(plain, 'export const plain = true;\n');
    const lines: string[] = [];

    const pins = await pinRunScripts([plain], dir, (line) => lines.push(line));

    expect(pins).toEqual([]);
    expect(lines).toEqual([]);
  });

  it('PinRunScripts_MoreThan200Selected_RefusesScriptLimitAtTheBoundary', async () => {
    const first = scriptId(1);
    const dirOne = await listedDir(
      Array.from({ length: 200 }, (_, index) => {
        const id = scriptId(index + 1);
        return { id, text: scriptText(id) };
      }),
    );
    const second = scriptId(201);
    const dirTwo = await listedDir([{ id: second, text: scriptText(second) }]);
    const paths = [
      ...Array.from({ length: 200 }, (_, index) =>
        join(dirOne, scriptFileName(scriptId(index + 1))),
      ),
      join(dirTwo, scriptFileName(second)),
    ];
    expect(scriptFileName(first)).toBe(`${first}.spec.ts`);

    // Positive control: 200 selected pins, the cap itself, passes.
    await expect(pinRunScripts(paths.slice(0, 200), dirOne, () => undefined)).resolves.toHaveLength(
      200,
    );
    const error = await captureCliErrorAsync(() => pinRunScripts(paths, dirOne, () => undefined));

    expect(error.code).toBe('script_limit');
    expect(error.message).toContain('200');
  });
});

describe('requireSentPins', () => {
  it('RequireSentPins_UnchangedFiles_Succeeds', async () => {
    const id = scriptId(1);
    const text = scriptText(id);
    const dir = await listedDir([{ id, text }]);
    const file = join(dir, scriptFileName(id));
    const sent = await pinRunScripts([file], dir, () => undefined);

    await expect(requireSentPins([file], dir, sent)).resolves.toBeUndefined();
  });

  it('RequireSentPins_FileEditedAfterSelection_RefusesScriptChanged', async () => {
    const id = scriptId(1);
    const text = scriptText(id);
    const dir = await listedDir([{ id, text }]);
    const file = join(dir, scriptFileName(id));
    const sent = await pinRunScripts([file], dir, () => undefined);

    await writeFile(file, `${text}// edited after selection\n`);
    const error = await captureCliErrorAsync(() => requireSentPins([file], dir, sent));

    expect(error.code).toBe('script_changed');
    expect(error.message).not.toContain(dir);
    expect(error.message).not.toContain('edited after selection');
  });

  it('RequireSentPins_ListNoLongerNamesTheScript_RefusesScriptChanged', async () => {
    const id = scriptId(1);
    const text = scriptText(id);
    const dir = await listedDir([{ id, text }]);
    const file = join(dir, scriptFileName(id));
    const sent = await pinRunScripts([file], dir, () => undefined);

    // The file is untouched; the list stops naming it, so the pins it would produce differ.
    await writeFile(join(dir, scriptListName), serializeScriptList([]));
    const error = await captureCliErrorAsync(() => requireSentPins([file], dir, sent));

    expect(error.code).toBe('script_changed');
  });
});

describe('samePins', () => {
  it('SamePins_AbsentOrReorderedOrDifferent_IsFalse', () => {
    const first = { script_id: scriptId(1), content_hash: contentHashOf(scriptText(scriptId(1))) };
    const second = { script_id: scriptId(2), content_hash: contentHashOf(scriptText(scriptId(2))) };

    expect(samePins(undefined, [])).toBe(false);
    expect(samePins([], undefined)).toBe(false);
    expect(samePins([], [])).toBe(true);
    expect(samePins([first, second], [first, second])).toBe(true);
    expect(samePins([first, second], [second, first])).toBe(false);
    expect(samePins([first], [first, second])).toBe(false);
    expect(samePins([first], [{ ...first, content_hash: second.content_hash }])).toBe(false);
  });
});
