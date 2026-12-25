// The Evidgate reporter the test step loads comes from the agent's own installation, never from the
// job's repository: its package and everything that package needs, mounted read-only.
import { readFile, realpath } from 'node:fs/promises';
import { dirname, join, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

import { errnoName } from '@evidgate/cli/shared';

import type { Mount } from './containerArgs.js';

/** Where the packages appear inside the test container. */
export const reporterModules = '/opt/evidgate/node_modules';

const reporterPackage = '@evidgate/playwright-reporter';

interface Manifest {
  readonly dependencies?: Readonly<Record<string, string>>;
}

/** Throws when the installation cannot be laid out, so the agent refuses to start. */
export async function reporterMounts(
  from: string = dirname(fileURLToPath(import.meta.url)),
): Promise<readonly Mount[]> {
  const found = new Map<string, string>();
  const pending = [{ name: reporterPackage, from }];
  for (let next = pending.pop(); next !== undefined; next = pending.pop()) {
    const directory = await packageDirectory(next.name, next.from);
    const known = found.get(next.name);
    if (known === directory) {
      continue;
    }
    // A package nested inside one already listed comes with that mount.
    if (known !== undefined && !insideAny(directory, found.values())) {
      throw new Error(`two installed copies of '${next.name}'; install the agent on its own`);
    }
    if (known === undefined) {
      found.set(next.name, directory);
    }
    const text = await readFile(join(directory, 'package.json'), 'utf8');
    const manifest = JSON.parse(text) as Manifest;
    for (const name of Object.keys(manifest.dependencies ?? {})) {
      pending.push({ name, from: directory });
    }
  }
  return [...found]
    .filter(([, directory]) => !insideAny(directory, found.values()))
    .map(([name, directory]) => ({
      source: directory,
      target: `${reporterModules}/${name}`,
      readOnly: true,
    }));
}

function insideAny(directory: string, others: Iterable<string>): boolean {
  return [...others].some((other) => directory.startsWith(`${other}${sep}`));
}

async function packageDirectory(name: string, from: string): Promise<string> {
  for (let directory = from; ; directory = dirname(directory)) {
    const candidate = join(directory, 'node_modules', name);
    try {
      await readFile(join(candidate, 'package.json'));
      return await realpath(candidate);
    } catch (error) {
      if (errnoName(error) !== 'ENOENT' && errnoName(error) !== 'ENOTDIR') {
        throw error;
      }
    }
    if (dirname(directory) === directory) {
      throw new Error(`the installed agent lacks the package '${name}'`);
    }
  }
}
