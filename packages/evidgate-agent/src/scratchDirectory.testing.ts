// A temporary directory per test, for files whose mode and location the test controls.
import { chmod, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach } from 'vitest';

export interface ScratchDirectory {
  /** The directory of the running test. */
  path(): string;
  /** Writes `content` to `name` under the directory, owner-only unless `mode` says otherwise. */
  write(name: string, content: string | Uint8Array, mode?: number): Promise<string>;
}

export function useScratchDirectory(): ScratchDirectory {
  let directory = '';
  beforeEach(async () => {
    directory = await mkdtemp(join(tmpdir(), 'evidgate-agent-spec-'));
  });
  afterEach(async () => {
    await rm(directory, { recursive: true, force: true });
  });
  return {
    path: () => directory,
    async write(name, content, mode = 0o600) {
      const target = join(directory, name);
      await writeFile(target, content, { mode });
      // The process umask can narrow the mode given at creation, so it is set again.
      await chmod(target, mode);
      return target;
    },
  };
}
