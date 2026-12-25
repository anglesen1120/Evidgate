// The reporter's package graph is resolved from the agent's own installation and mounted read-only.
import { mkdir, realpath, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { useScratchDirectory, type ScratchDirectory } from '../scratchDirectory.testing.js';

import { reporterModules, reporterMounts } from './reporterMounts.js';

const pkg = '@evidgate/playwright-reporter';

async function writePackage(
  root: string,
  location: string,
  manifest: Record<string, unknown>,
): Promise<string> {
  const directory = join(root, location);
  await mkdir(directory, { recursive: true });
  await writeFile(join(directory, 'package.json'), JSON.stringify(manifest));
  return directory;
}

describe('reporterMounts', () => {
  const scratch: ScratchDirectory = useScratchDirectory();

  it('reporterMounts_DependencyGraph_EveryPackageIsMountedReadOnlyAtItsTarget', async () => {
    const root = scratch.path();
    const reporter = await writePackage(root, `node_modules/${pkg}`, {
      dependencies: { 'dep-a': '1.0.0' },
    });
    await writePackage(root, 'node_modules/dep-a', { dependencies: { 'dep-b': '1.0.0' } });
    await writePackage(root, 'node_modules/dep-b', {});
    expect(await reporterMounts(reporter)).toEqual([
      { source: await realpath(reporter), target: `${reporterModules}/${pkg}`, readOnly: true },
      {
        source: await realpath(join(root, 'node_modules/dep-a')),
        target: `${reporterModules}/dep-a`,
        readOnly: true,
      },
      {
        source: await realpath(join(root, 'node_modules/dep-b')),
        target: `${reporterModules}/dep-b`,
        readOnly: true,
      },
    ]);
  });

  it('reporterMounts_TransitiveDependencyInsideAnOuterPackage_IsNotMountedTwice', async () => {
    const root = scratch.path();
    const reporter = await writePackage(root, `node_modules/${pkg}`, {
      dependencies: { 'dep-a': '1.0.0' },
    });
    await writePackage(root, 'node_modules/dep-a', { dependencies: { 'dep-b': '1.0.0' } });
    await writePackage(root, 'node_modules/dep-a/node_modules/dep-b', {});
    const mounts = await reporterMounts(reporter);
    expect(mounts.map((mount) => mount.target)).toEqual([
      `${reporterModules}/${pkg}`,
      `${reporterModules}/dep-a`,
    ]);
  });

  it('reporterMounts_MissingDependency_Throws', async () => {
    const root = scratch.path();
    const reporter = await writePackage(root, `node_modules/${pkg}`, {
      dependencies: { 'dep-missing': '1.0.0' },
    });
    await expect(reporterMounts(reporter)).rejects.toThrow("lacks the package 'dep-missing'");
  });

  it('reporterMounts_MissingReporterPackage_Throws', async () => {
    const root = scratch.path();
    await mkdir(join(root, 'node_modules'), { recursive: true });
    await expect(reporterMounts(root)).rejects.toThrow(`lacks the package '${pkg}'`);
  });

  it('reporterMounts_TwoCopiesOfTheSamePackage_Throws', async () => {
    const root = scratch.path();
    const reporter = await writePackage(root, `node_modules/${pkg}`, {
      dependencies: { 'dep-a': '1.0.0', 'dep-c': '1.0.0' },
    });
    await writePackage(root, 'node_modules/dep-c', { dependencies: { 'dep-b': '1.0.0' } });
    await writePackage(root, 'node_modules/dep-c/node_modules/dep-b', {});
    await writePackage(root, 'node_modules/dep-a', { dependencies: { 'dep-b': '1.0.0' } });
    await writePackage(root, 'node_modules/dep-b', {});
    await expect(reporterMounts(reporter)).rejects.toThrow("two installed copies of 'dep-b'");
  });
});
