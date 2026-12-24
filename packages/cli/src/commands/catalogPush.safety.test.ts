// `evidgate catalog push` hostile-tree boundaries: a local refusal sends no request at all (no token exchange either),
// a symlinked suite manifest is not followed, a sidecar naming a symlink is refused, and a control character in a
// directory name is escaped in the refusal.
import { symlink } from 'node:fs/promises';
import { join } from 'node:path';

import { beforeEach, describe, expect, it } from 'vitest';

import { resetSecrets } from '../redact.js';

import { bareEnv, runCli, startCountingServer, useCatalogPushSpec } from './catalogPush.testing.js';

const annotated = "// evidgate.id c1\ntest('x', () => {});\n";

describe('CatalogPush_Safety', () => {
  const { tempDir, repo } = useCatalogPushSpec();

  beforeEach(() => {
    resetSecrets();
  });

  function pushEnv(serverUrl: string, cacheDir: string): Record<string, string> {
    // A cache dir with no token, so an implementation that reached for a token would exchange over the wire.
    return {
      ...bareEnv({ EVIDGATE_API_URL: serverUrl, EVIDGATE_CACHE_DIR: cacheDir }),
      EVIDGATE_INGEST_TOKEN: 'egt_ingest_secret_for_safety_test',
    };
  }

  it('refuses a test file that is not valid UTF-8 without opening a connection', async () => {
    const root = await repo({
      'tests/bad.test.ts': new Uint8Array([0x65, 0x76, 0xff]),
      'tests/ok.test.ts': annotated,
    });
    const server = await startCountingServer();
    try {
      const result = await runCli(
        ['catalog', 'push', '--root', root, '--commit', 'abcdef0'],
        pushEnv(server.url, await tempDir()),
      );

      expect(result.exit).toBe(3);
      expect(result.stderr).toContain('catalog_tree_refused');
      expect(result.stderr).toContain('tests/bad.test.ts is not valid UTF-8');
      expect(server.hits()).toBe(0);
    } finally {
      await server.close();
    }
  });

  it('refuses a sidecar that names a symlink inside the tree without opening a connection', async () => {
    const root = await repo({
      'tests/ok.test.ts': annotated,
      'tests/evidgate.cases.yaml': 'cases:\n  - file: link.txt\n',
    });
    await symlink(join(root, 'tests', 'ok.test.ts'), join(root, 'tests', 'link.txt'));
    const server = await startCountingServer();
    try {
      const result = await runCli(
        ['catalog', 'push', '--root', root, '--commit', 'abcdef0'],
        pushEnv(server.url, await tempDir()),
      );

      expect(result.exit).toBe(3);
      expect(result.stderr).toContain('catalog_tree_refused');
      expect(result.stderr).toContain('names a file that is not in the tree');
      expect(server.hits()).toBe(0);
    } finally {
      await server.close();
    }
  });

  it('refuses a control character in a directory name, naming only the escaped relative path', async () => {
    const root = await repo({ 'dir\u0001x/a.test.ts': annotated });
    const server = await startCountingServer();
    try {
      const result = await runCli(
        ['catalog', 'push', '--root', root, '--commit', 'abcdef0'],
        pushEnv(server.url, await tempDir()),
      );

      expect(result.exit).toBe(3);
      expect(result.stderr).toContain('catalog_tree_refused');
      expect(result.stderr).toContain('dir\\u0001x/a.test.ts');
      expect(result.stderr).not.toContain(root);
      expect(server.hits()).toBe(0);
    } finally {
      await server.close();
    }
  });

  it('does not follow a root suite manifest that is a symlink, and ignores a nested one', async () => {
    const outside = await repo({
      'evidgate.suites.yaml':
        'version: 1\nsuites:\n  - slug: leak\n    name: Leak\n    members: []\n',
    });
    const root = await repo({
      'a.test.ts': annotated,
      'nested/evidgate.suites.yaml':
        'version: 1\nsuites:\n  - slug: nested\n    name: Nested\n    members: []\n',
      'blob.png': new Uint8Array([0xff, 0xfe, 0x00]),
    });
    await symlink(join(outside, 'evidgate.suites.yaml'), join(root, 'evidgate.suites.yaml'));

    const result = await runCli(
      ['catalog', 'push', '--root', root, '--dry-run', '--json'],
      bareEnv(),
    );

    expect(result.exit).toBe(0);
    const parsed = JSON.parse(result.stdout) as {
      files: Array<{ path: string }>;
      suites: string[];
    };
    expect(parsed.files.map((file) => file.path)).toEqual(['a.test.ts']);
    expect(parsed.suites).toEqual([]);
    expect(result.stdout).not.toContain('leak');
    expect(result.stdout).not.toContain('nested');
  });
});
