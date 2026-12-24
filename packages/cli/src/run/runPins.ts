// What a local run states about the approved scripts it executes: pinned before the run is
// created and judged again just before Playwright starts, so an edit never runs unpinned.
import type { ScriptRevisionPin } from '@evidgate/sdk';

import { CliError, escapeControlCharacters } from '../errors.js';
import { pinSelectedScripts } from '../scripts/scriptCheck.js';

/** Pins the selected spec files; each draft that carries a marker is named once on stderr. */
export async function pinRunScripts(
  files: readonly string[],
  rootDir: string,
  stderr: (text: string) => void,
): Promise<readonly ScriptRevisionPin[]> {
  const selected = await pinSelectedScripts(files, rootDir);
  for (const file of new Set(selected.unapproved)) {
    const named = escapeControlCharacters(file);
    stderr(`evidgate: ${named} is not an approved script; it runs without a pin\n`);
  }
  return selected.pins;
}

/** Whether two pin lists hold the same pairs in the same order; absent is never equal. */
export function samePins(
  left: readonly ScriptRevisionPin[] | undefined,
  right: readonly ScriptRevisionPin[] | undefined,
): boolean {
  if (left === undefined || right === undefined) return false;
  return (
    left.length === right.length &&
    left.every((pin, index) => {
      const other = right[index];
      return (
        other !== undefined &&
        pin.script_id === other.script_id &&
        pin.content_hash === other.content_hash
      );
    })
  );
}

/** Refuses when the selected files no longer produce the pins that were sent. */
export async function requireSentPins(
  files: readonly string[],
  rootDir: string,
  sent: readonly ScriptRevisionPin[],
): Promise<void> {
  const now = (await pinSelectedScripts(files, rootDir)).pins;
  if (samePins(now, sent)) return;
  throw new CliError('an approved script changed after it was selected', {
    code: 'script_changed',
    hint: 'run the same command again to pin the current text',
  });
}
