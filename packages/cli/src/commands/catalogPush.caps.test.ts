// `evidgate catalog push` local caps: a tree at each cap is accepted and one over is
// refused before any token or request; refusals name relative paths only.
import { mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { beforeEach, describe, expect, it } from 'vitest';

import { resetSecrets } from '../redact.js';
import { maxCaseRegistrationBytes } from '../requestCaps.js';

import {
  isValidRepoPath,
  maxCatalogContentChars,
  maxCatalogFiles,
  maxCatalogPathLength,
  maxCatalogSidecarChars,
  maxCatalogSuiteEdges,
  maxCatalogSuiteMembers,
  maxCatalogSuites,
  maxCatalogSuitesManifestChars,
} from './catalogPushDiscovery.js';
import { bareEnv, runCli, useCatalogPushSpec } from './catalogPush.testing.js';

const marker = 'evidgate.id';

describe('CatalogPush_LocalCaps', () => {
  const { repo } = useCatalogPushSpec('evidgate-catalog-caps-');

  beforeEach(() => {
    resetSecrets();
  });

  it('accepts one file at the content cap and refuses one character over', async () => {
    const root = await repo({});
    const path = join(root, 'tests/cap.test.ts');
    await mkdir(join(root, 'tests'), { recursive: true });
    const atCap = marker + 'a'.repeat(maxCatalogContentChars - marker.length);
    await writeFile(path, atCap);
    const pass = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());
    expect(pass.exit).toBe(0);

    await writeFile(path, `${atCap}a`);
    const over = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());
    expect(over.exit).toBe(3);
    expect(over.stderr).toContain('catalog_tree_refused');
    expect(over.stderr).toContain('tests/cap.test.ts');
    expect(over.stderr).toContain(`${maxCatalogContentChars} characters`);
  });

  it('accepts a sidecar at its cap and refuses one character over', async () => {
    const root = await repo({});
    const path = join(root, 'evidgate.cases.yaml');
    const prefix = 'cases: []\n# ';
    const atCap = prefix + 'x'.repeat(maxCatalogSidecarChars - prefix.length);
    await writeFile(path, atCap);
    const pass = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());
    expect(pass.exit).toBe(0);

    await writeFile(path, `${atCap}x`);
    const over = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());
    expect(over.exit).toBe(3);
    expect(over.stderr).toContain('catalog_tree_refused');
    expect(over.stderr).toContain('evidgate.cases.yaml');
    expect(over.stderr).toContain(`${maxCatalogSidecarChars} characters`);
  });

  it('accepts a suite manifest at its cap and refuses one character over', async () => {
    const root = await repo({});
    const path = join(root, 'evidgate.suites.yaml');
    const prefix = 'suites:\n  - slug: smoke\n# ';
    const atCap = prefix + 'x'.repeat(maxCatalogSuitesManifestChars - prefix.length);
    await writeFile(path, atCap);
    const pass = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());
    expect(pass.exit).toBe(0);
    expect(pass.stdout).toContain('suite smoke\n');

    await writeFile(path, `${atCap}x`);
    const over = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());
    expect(over.exit).toBe(3);
    expect(over.stderr).toContain('catalog_tree_refused');
    expect(over.stderr).toContain('evidgate.suites.yaml');
    expect(over.stderr).toContain(`${maxCatalogSuitesManifestChars} characters`);
  });

  it.each([
    [
      'suite count',
      maxCatalogSuites,
      (n: number) =>
        JSON.stringify({ suites: Array.from({ length: n }, (_v, i) => ({ slug: `s${i}` })) }),
    ],
    [
      'members',
      maxCatalogSuiteMembers,
      (n: number) =>
        JSON.stringify({
          suites: [{ slug: 's', members: Array.from({ length: n }, (_v, i) => `m${i}`) }],
        }),
    ],
    [
      'edges',
      maxCatalogSuiteEdges,
      (n: number) =>
        JSON.stringify({
          suites: [
            { slug: 's', members: [], edges: Array.from({ length: n }, (_v, i) => [`a${i}`, 'b']) },
          ],
        }),
    ],
  ])('suite manifest %s: at limit passes, one over refuses', async (_label, limit, build) => {
    const passRoot = await repo({ 'evidgate.suites.yaml': build(limit) });
    const pass = await runCli(['catalog', 'push', '--root', passRoot, '--dry-run'], bareEnv());
    expect(pass.exit).toBe(0);

    const overRoot = await repo({ 'evidgate.suites.yaml': build(limit + 1) });
    const over = await runCli(['catalog', 'push', '--root', overRoot, '--dry-run'], bareEnv());
    expect(over.exit).toBe(3);
    expect(over.stderr).toContain('catalog_tree_refused');
    expect(over.stderr).toContain('evidgate.suites.yaml');
  });

  it('accepts the maximum file count and refuses one more file', async () => {
    const root = await repo({});
    const dir = join(root, 'tests');
    await mkdir(dir, { recursive: true });
    const write = (index: number) =>
      writeFile(join(dir, `f${String(index).padStart(4, '0')}.test.ts`), marker);
    for (let i = 0; i < maxCatalogFiles; i += 1) {
      await write(i);
    }
    const pass = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());
    expect(pass.exit).toBe(0);

    await write(maxCatalogFiles);
    const over = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());
    expect(over.exit).toBe(3);
    expect(over.stderr).toContain('catalog_tree_refused');
    expect(over.stderr).toContain(`${maxCatalogFiles}-file cap`);
  });

  it('validates repository paths at the 1024-character cap', () => {
    expect(isValidRepoPath('a'.repeat(maxCatalogPathLength))).toBe(true);
    expect(isValidRepoPath('a'.repeat(maxCatalogPathLength + 1))).toBe(false);
    expect(isValidRepoPath('')).toBe(false);
    expect(isValidRepoPath('/abs.test.ts')).toBe(false);
    expect(isValidRepoPath('dir/')).toBe(false);
    expect(isValidRepoPath('dir\\x.test.ts')).toBe(false);
    expect(isValidRepoPath('dir/../x.test.ts')).toBe(false);
    expect(isValidRepoPath('dir/./x.test.ts')).toBe(false);
    expect(isValidRepoPath('dir//x.test.ts')).toBe(false);
    expect(isValidRepoPath('dir/\u0000x.test.ts')).toBe(false);
  });

  it('accepts a body exactly at the 16 MiB cap and refuses one byte over', async () => {
    const root = await repo({});
    const paths = Array.from({ length: 9 }, (_v, i) => `tests/f${i}.test.ts`);
    const template = {
      commit_sha: 'abcdef0',
      files: paths.map((path) => ({ path, content: '' })),
    };
    const overhead = Buffer.byteLength(JSON.stringify(template), 'utf8');
    let remaining = maxCaseRegistrationBytes - overhead - paths.length * marker.length;
    expect(remaining).toBeGreaterThan(0);
    const contents = paths.map(() => marker);
    for (let i = 0; i < paths.length - 1; i += 1) {
      const take = Math.min(maxCatalogContentChars - marker.length, remaining);
      contents[i] = marker + 'a'.repeat(take);
      remaining -= take;
    }
    const lastPath = paths[paths.length - 1];
    if (lastPath === undefined) {
      throw new Error('expected a last path');
    }
    const lastContent = contents[paths.length - 1] ?? marker;
    expect(lastContent.length).toBeLessThanOrEqual(maxCatalogContentChars);
    await mkdir(join(root, 'tests'), { recursive: true });
    await Promise.all(
      paths.map((path, index) => writeFile(join(root, path), contents[index] ?? '')),
    );
    const pass = await runCli(
      ['catalog', 'push', '--root', root, '--dry-run', '--commit', 'abcdef0'],
      bareEnv(),
    );
    expect(pass.exit).toBe(0);

    await writeFile(join(root, lastPath), `${lastContent}a`);
    const over = await runCli(
      ['catalog', 'push', '--root', root, '--dry-run', '--commit', 'abcdef0'],
      bareEnv(),
    );
    expect(over.exit).toBe(3);
    expect(over.stderr).toContain('catalog_tree_refused');
    expect(over.stderr).toContain(`${maxCaseRegistrationBytes}-byte cap`);
  });
});
