// `evidgate catalog push` local selection: only annotated supported test files, sidecars
// and sidecar-listed files are sent; `.git`, `node_modules`, `.gitignore` rules (nested,
// negation, globs) and symlinks out of the root are never walked; order is deterministic.
import { symlink } from 'node:fs/promises';
import { join } from 'node:path';

import { beforeEach, describe, expect, it } from 'vitest';

import { resetSecrets } from '../redact.js';

import { jsonResponse, stubFetch } from './cliSpec.testing.js';
import {
  bareEnv,
  emptyReport,
  runCli,
  seededPushEnv,
  useCatalogPushSpec,
} from './catalogPush.testing.js';

const marker = "import { test } from '@playwright/test';\n// evidgate.id c\n";

describe('CatalogPush_IgnoresNonTestFiles', () => {
  const { tempDir, repo } = useCatalogPushSpec();

  beforeEach(() => {
    resetSecrets();
  });

  it('selects only annotated supported tests, sidecar files and the root suite manifest', async () => {
    const root = await repo({
      '.gitignore': [
        '# root rules',
        'ignored/',
        '*.skip.ts',
        '!keep.skip.ts',
        '**/generated/',
        'temp?.test.ts',
        '[abc].test.ts',
        '',
      ].join('\n'),
      '.git/bad.test.ts': new Uint8Array([0xff]),
      'node_modules/pkg/bad.test.ts': new Uint8Array([0xff]),
      'ignored/bad.test.ts': new Uint8Array([0xff]),
      'src/generated/bad.test.ts': new Uint8Array([0xff]),
      'src/annotated.test.ts': marker,
      'src/annotated.test.tsx': marker,
      'src/annotated.test.js': marker,
      'src/annotated.test.jsx': marker,
      'src/annotated.test.mjs': marker,
      'src/annotated.test.cjs': marker,
      'src/annotated.test.mts': marker,
      'src/annotated.test.cts': marker,
      'src/annotated.test.py': marker,
      'src/plain.test.ts': "import { test } from 'vitest';\ntest('plain', () => {});\n",
      'src/readme.md': 'evidgate.id in markdown\n',
      'src/data.json': '{"note":"evidgate.id"}\n',
      'src/script.go': '// evidgate.id\n',
      'src/drop.skip.ts': marker,
      'src/keep.skip.ts': marker,
      'src/temp1.test.ts': marker,
      'src/a.test.ts': marker,
      'src/c.test.ts': marker,
      'src/d.test.ts': marker,
      'src/nested/.gitignore': '*.local.ts\n!keep.local.ts\n',
      'src/nested/drop.local.ts': marker,
      'src/nested/keep.local.ts': marker,
      'src/cases/evidgate.cases.yaml': 'cases:\n  - file: helper.md\n',
      'src/cases/helper.md': 'helper without the marker\n',
      'evidgate.suites.yaml': 'suites:\n  - slug: unit\n',
    });
    const env = await seededPushEnv(await tempDir());
    const stub = stubFetch(() => jsonResponse(200, emptyReport()));
    const result = await runCli(['catalog', 'push', '--root', root, '--commit', 'abcdef0'], env, {
      fetch: stub.fetchImpl,
    });

    expect(result.exit).toBe(0);
    expect(stub.calls).toHaveLength(1);
    const body = stub.calls[0]?.json as {
      files?: Array<{ path?: string; content?: string }>;
      suites_manifest?: string;
    };
    expect(body.files?.map((file) => file.path)).toEqual([
      'src/annotated.test.cjs',
      'src/annotated.test.cts',
      'src/annotated.test.js',
      'src/annotated.test.jsx',
      'src/annotated.test.mjs',
      'src/annotated.test.mts',
      'src/annotated.test.py',
      'src/annotated.test.ts',
      'src/annotated.test.tsx',
      'src/cases/evidgate.cases.yaml',
      'src/cases/helper.md',
      'src/d.test.ts',
      'src/keep.skip.ts',
      'src/nested/keep.local.ts',
    ]);
    expect(body.files?.find((file) => file.path === 'src/cases/helper.md')?.content).toBe(
      'helper without the marker\n',
    );
    expect(body.suites_manifest).toBe('suites:\n  - slug: unit\n');
  });

  it('does not follow a symlink that leaves the root', async () => {
    const outside = await repo({
      'leak.test.ts': marker,
      'dir/also.test.ts': marker,
    });
    const root = await repo({ 'inside.test.ts': marker });
    await symlink(join(outside, 'leak.test.ts'), join(root, 'linked.test.ts'));
    await symlink(join(outside, 'dir'), join(root, 'linked-dir'));
    const result = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());

    expect(result.exit).toBe(0);
    expect(result.stderr).toBe('');
    expect(result.stdout).toContain('file inside.test.ts bytes=');
    expect(result.stdout).not.toContain('leak.test.ts');
    expect(result.stdout).not.toContain('linked.test.ts');
    expect(result.stdout).not.toContain('linked-dir');
  });

  it('does not follow a symlink that stays inside the root', async () => {
    const root = await repo({
      'real.test.ts': marker,
      'node_modules/pkg/vendored.test.ts': marker,
    });
    await symlink(join(root, 'real.test.ts'), join(root, 'alias.test.ts'));
    await symlink(join(root, 'node_modules', 'pkg'), join(root, 'vendored'));
    const result = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());

    expect(result.exit).toBe(0);
    expect(result.stdout).toContain('file real.test.ts bytes=');
    expect(result.stdout).not.toContain('alias.test.ts');
    expect(result.stdout).not.toContain('vendored');
  });

  it('refuses a .gitignore pattern it cannot compile', async () => {
    const root = await repo({ '.gitignore': '[z-a]\n', 'a.test.ts': marker });
    const result = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());

    expect(result.exit).toBe(3);
    expect(result.stderr).toContain('catalog_tree_refused');
  });

  it('reads backslash escapes the way git does, so an escaped name stays ignored', async () => {
    const root = await repo({
      '.gitignore': '\\[id\\].test.ts\nprivate\\ tests/\n\\#notes.test.ts\nlast\\ \n',
      '[id].test.ts': marker,
      'i.test.ts': marker,
      'private tests/secret.test.ts': marker,
      '#notes.test.ts': marker,
      'last /trailing.test.ts': marker,
    });
    const result = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());

    expect(result.exit).toBe(0);
    expect(result.stdout.split('\n').filter((line) => line.startsWith('file '))).toEqual([
      expect.stringContaining('file i.test.ts '),
    ]);
  });

  it.each(['[[:digit:]].test.ts', '[]a].test.ts', '[\\]].test.ts', 'dangling\\'])(
    'refuses the tree on the pattern %s rather than guess',
    async (pattern) => {
      const root = await repo({ '.gitignore': `${pattern}\n`, 'a.test.ts': marker });
      const result = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());

      expect(result.exit).toBe(3);
      expect(result.stderr).toContain('catalog_tree_refused');
    },
  );

  it('is deterministic across repeated dry-runs', async () => {
    const root = await repo({
      'z.test.ts': marker,
      'a.test.ts': marker,
      'm/evidgate.cases.yaml': 'cases:\n  - file: b.txt\n  - file: a.txt\n',
      'm/a.txt': 'a\n',
      'm/b.txt': 'b\n',
    });
    const first = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());
    const second = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());

    expect(first.exit).toBe(0);
    expect(second.exit).toBe(0);
    expect(second.stdout).toBe(first.stdout);
    const files = first.stdout
      .split('\n')
      .filter((line) => line.startsWith('file '))
      .map((line) => line.split(' ')[1]);
    expect(files).toEqual([
      'a.test.ts',
      'm/a.txt',
      'm/b.txt',
      'm/evidgate.cases.yaml',
      'z.test.ts',
    ]);
  });

  it('refuses a sidecar path outside its directory and a nested sidecar that names a missing file', async () => {
    const outside = await repo({ 'evidgate.cases.yaml': 'cases:\n  - file: ../escape.txt\n' });
    const outsideResult = await runCli(
      ['catalog', 'push', '--root', outside, '--dry-run'],
      bareEnv(),
    );
    expect(outsideResult.exit).toBe(3);
    expect(outsideResult.stderr).toContain('catalog_tree_refused');

    const nested = await repo({
      'tests/evidgate.cases.yaml': 'cases:\n  - file: missing.txt\n',
    });
    const missing = await runCli(['catalog', 'push', '--root', nested, '--dry-run'], bareEnv());
    expect(missing.exit).toBe(3);
    expect(missing.stderr).toContain('catalog_tree_refused');
    expect(missing.stderr).toContain('tests/evidgate.cases.yaml');
  });

  it('ignores a directory/file rule from a nested .gitignore and supports ? and character classes', async () => {
    const root = await repo({
      'a/.gitignore': 'drop/\nfile?.ts\n[x-z].ts\n',
      'a/drop/bad.test.ts': new Uint8Array([0xff]),
      'a/file1.ts': marker,
      'a/file2.ts': marker,
      'a/x.ts': marker,
      'a/y.ts': marker,
      'a/keep.ts': marker,
    });
    const result = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());

    expect(result.exit).toBe(0);
    const lines = result.stdout.split('\n').filter((line) => line.startsWith('file '));
    expect(lines.map((line) => line.split(' ')[1])).toEqual(['a/keep.ts']);
  });
});
