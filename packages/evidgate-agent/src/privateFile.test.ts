// A key or secret file is a regular file read under a cap; on POSIX only its owner may read it.
// A problem names the path and mode, never a byte of content.
import { mkdir } from 'node:fs/promises';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { createLogSink } from './logSink.testing.js';
import { readPrivateFile } from './privateFile.js';
import { useScratchDirectory } from './scratchDirectory.testing.js';

const scratch = useScratchDirectory();

describe('readPrivateFile', () => {
  it('accepts an owner-only file and returns its text', async () => {
    for (const mode of [0o600, 0o400]) {
      const content = `owner-only-content-${mode.toString(8)}`;
      const path = await scratch.write(`key-${mode.toString(8)}.pem`, content, mode);
      const sink = createLogSink();

      const result = await readPrivateFile(path, 1024, sink.log, 'linux');

      expect(result).toEqual({ ok: true, text: content });
      expect(sink.lines).toEqual([]);
    }
  });

  it('refuses a group- or other-readable file naming path and mode, not content', async () => {
    for (const mode of [0o640, 0o604, 0o644, 0o660]) {
      const content = `private-sentinel-${mode.toString(8)}`;
      const path = await scratch.write(`readable-${mode.toString(8)}.pem`, content, mode);

      const result = await readPrivateFile(path, 1024, createLogSink().log, 'linux');

      expect(result.ok).toBe(false);
      if (!result.ok) {
        const expectedMode = (mode & 0o777).toString(8).padStart(4, '0');
        expect(result.problem).toContain(path);
        expect(result.problem).toContain(expectedMode);
        expect(result.problem).toContain('chmod 600');
        expect(result.problem).not.toContain(content);
      }
    }
  });

  it('refuses a directory as not a regular file', async () => {
    const path = join(scratch.path(), 'a-directory');
    await mkdir(path, { mode: 0o700 });

    const result = await readPrivateFile(path, 1024, createLogSink().log, 'linux');

    expect(result.ok).toBe(false);
    if (!result.ok) {
      expect(result.problem).toBe(`${path} is not a regular file`);
    }
  });

  it('refuses an empty file', async () => {
    const path = await scratch.write('empty.pem', '', 0o600);

    const result = await readPrivateFile(path, 1024, createLogSink().log, 'linux');

    expect(result.ok).toBe(false);
    if (!result.ok) {
      expect(result.problem).toBe(`${path} is empty`);
    }
  });

  it('refuses a file larger than its cap, and accepts one exactly at the cap', async () => {
    const over = await scratch.write('over.pem', 'x'.repeat(11), 0o600);
    const atCap = await scratch.write('at-cap.pem', 'x'.repeat(10), 0o600);

    const refused = await readPrivateFile(over, 10, createLogSink().log, 'linux');
    const accepted = await readPrivateFile(atCap, 10, createLogSink().log, 'linux');

    expect(refused.ok).toBe(false);
    if (!refused.ok) {
      expect(refused.problem).toBe(`${over} is larger than 10 bytes`);
    }
    expect(accepted.ok).toBe(true);
  });

  it('refuses a missing file naming the path and errno', async () => {
    const path = join(scratch.path(), 'missing.pem');

    const result = await readPrivateFile(path, 1024, createLogSink().log, 'linux');

    expect(result.ok).toBe(false);
    if (!result.ok) {
      expect(result.problem).toBe(`${path} cannot be read (ENOENT)`);
    }
  });

  it('skips the mode check on win32 and logs file_mode_unchecked once', async () => {
    const path = await scratch.write('windows.pem', 'windows-content', 0o644);
    const sink = createLogSink();

    const first = await readPrivateFile(path, 1024, sink.log, 'win32');
    const second = await readPrivateFile(path, 1024, sink.log, 'win32');

    expect(first).toEqual({ ok: true, text: 'windows-content' });
    expect(second).toEqual({ ok: true, text: 'windows-content' });
    expect(sink.lines).toHaveLength(1);
    expect(sink.events()[0]).toMatchObject({ event: 'file_mode_unchecked', code: 'windows' });
    // Positive control: the same mode is refused when the platform check applies.
    const posix = await readPrivateFile(path, 1024, createLogSink().log, 'linux');
    expect(posix.ok).toBe(false);
  });
});
