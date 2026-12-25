import { chmod, lstat, mkdir, symlink, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { useScratchDirectory } from '../scratchDirectory.testing.js';
import { measureTrees, removeTree } from './tree.js';

const uid = typeof process.getuid === 'function' ? process.getuid() : 0;
const scratch = useScratchDirectory();

async function directory(): Promise<string> {
  const path = join(scratch.path(), 'tree');
  await mkdir(path, { mode: 0o700 });
  return path;
}

async function onDisk(path: string): Promise<number> {
  return (await lstat(path)).blocks * 512;
}

async function missing(path: string): Promise<boolean> {
  return lstat(path).then(
    () => false,
    () => true,
  );
}

describe('measureTrees', () => {
  it('measureTrees_Files_CountsOnDiskBlocks', async () => {
    const tree = await directory();
    await writeFile(join(tree, 'file'), Buffer.alloc(64 * 1024, 1), { mode: 0o600 });

    const expected = (await onDisk(tree)) + (await onDisk(join(tree, 'file')));
    expect(await measureTrees([tree])).toBe(expected);
  });

  it('measureTrees_Symlink_DoesNotCountTheTarget', async () => {
    const tree = await directory();
    const target = await scratch.write('target', Buffer.alloc(256 * 1024, 2));
    await symlink(target, join(tree, 'link'));

    const measured = await measureTrees([tree]);

    expect(measured).toBe((await onDisk(tree)) + (await onDisk(join(tree, 'link'))));
    expect(measured).toBeLessThan((await lstat(target)).size);
  });

  it('measureTrees_EntryGone_IsIgnored', async () => {
    const tree = await directory();

    expect(await measureTrees([tree, join(tree, 'already-gone')])).toBe(await onDisk(tree));
  });

  it('measureTrees_UnreadableDirectory_Throws', async () => {
    if (uid === 0) {
      return;
    }
    const tree = await directory();
    await chmod(tree, 0o000);
    try {
      await expect(measureTrees([tree])).rejects.toThrow('cannot be measured');
    } finally {
      await chmod(tree, 0o700);
    }
  });

  it('measureTrees_AbortedSignal_Throws', async () => {
    const tree = await directory();

    await expect(measureTrees([tree], AbortSignal.abort())).rejects.toThrow('cannot be measured');
  });
});

// A stand-in `du` first on the path, for what the real one does only under load.
async function withDu<T>(body: string, action: () => Promise<T>): Promise<T> {
  const bin = join(scratch.path(), 'bin');
  await mkdir(bin);
  await writeFile(join(bin, 'du'), `#!/bin/sh\n${body}\n`, { mode: 0o700 });
  const path = process.env['PATH'];
  process.env['PATH'] = `${bin}:${path ?? ''}`;
  try {
    return await action();
  } finally {
    process.env['PATH'] = path;
  }
}

const vanishedLine = 'echo "du: cannot access \'x\': No such file or directory" >&2';

describe('measureTrees under a changing tree', () => {
  it('measureTrees_DuEndedAfterAVanishedEntry_Throws', async () => {
    const tree = await directory();

    await withDu(`${vanishedLine}\nkill -9 $$`, async () => {
      await expect(measureTrees([tree])).rejects.toThrow('cannot be measured');
    });
  });

  it('measureTrees_ThousandsOfVanishedEntries_StillGivesTheTotal', async () => {
    const tree = await directory();
    const body = `i=0\nwhile [ $i -lt 3000 ]; do ${vanishedLine}; i=$((i+1)); done\nprintf '8\\t.\\n'\nexit 1`;

    await withDu(body, async () => {
      expect(await measureTrees([tree])).toBe(8192);
    });
  });

  it('measureTrees_NoTotalForATreeThatExists_Throws', async () => {
    const tree = await directory();

    await withDu(`${vanishedLine}\nexit 1`, async () => {
      await expect(measureTrees([tree])).rejects.toThrow('cannot be measured');
    });
  });
});

describe('removeTree', () => {
  it('removeTree_Missing_Resolves', async () => {
    await expect(removeTree(join(scratch.path(), 'never'))).resolves.toBeUndefined();
  });

  it('removeTree_LockedDirectoriesAndOutwardLink_RemovesAllAndKeepsTheTarget', async () => {
    const tree = await directory();
    const kept = await scratch.write('kept', Buffer.from('kept'));
    await mkdir(join(tree, 'locked'), { mode: 0o700 });
    await writeFile(join(tree, 'locked', 'file'), 'x');
    await symlink(kept, join(tree, 'locked', 'out'));
    await chmod(join(tree, 'locked'), 0o000);

    await removeTree(tree);

    expect(await missing(tree)).toBe(true);
    expect(await missing(kept)).toBe(false);
  });

  // macOS refuses such a name; Linux, where jobs run, takes any bytes.
  it.runIf(process.platform === 'linux')(
    'removeTree_NameThatIsNotUtf8_IsMeasuredAndRemoved',
    async () => {
      const tree = await directory();
      const odd = Buffer.concat([Buffer.from(`${tree}/`), Buffer.from([0xff, 0xfe])]);
      await writeFile(odd, 'x');

      expect(await measureTrees([tree])).toBeGreaterThan(0);
      await removeTree(tree);

      expect(await missing(tree)).toBe(true);
    },
  );
});
