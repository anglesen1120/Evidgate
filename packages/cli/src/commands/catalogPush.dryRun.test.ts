// `evidgate catalog push --dry-run`: selects the exact tree a real push sends, prints
// files/bytes/suites, needs no token and opens no connection.
import { beforeEach, describe, expect, it } from 'vitest';

import { resetSecrets } from '../redact.js';

import { jsonResponse, stubFetch } from './cliSpec.testing.js';
import {
  bareEnv,
  emptyReport,
  mintedToken,
  project,
  runCli,
  seededPushEnv,
  startCountingServer,
  useCatalogPushSpec,
} from './catalogPush.testing.js';

const annotated =
  "import { test } from '@playwright/test';\n// evidgate.id case-1\ntest('x', () => {});\n";

describe('CatalogPush_DryRun_SendsNothing', () => {
  const { tempDir, repo } = useCatalogPushSpec();

  beforeEach(() => {
    resetSecrets();
  });

  it('prints the selected files, bytes and suites and sends no request', async () => {
    const root = await repo({
      '.gitignore': 'ignored/\n*.skip.ts\n!keep.skip.ts\n',
      'ignored/covered.test.ts': annotated,
      'node_modules/pkg/mod.test.ts': annotated,
      '.git/hooks/test.ts': annotated,
      'tests/annotated.test.ts': annotated,
      'tests/keep.skip.ts': annotated,
      'tests/drop.skip.ts': annotated,
      'tests/no-marker.test.ts': "test('x', () => {});\n",
      'tests/other.txt': 'evidgate.id unsupported extension\n',
      'tests/test_x.py': '# evidgate.id py-1\n',
      'tests/fixtures/evidgate.cases.yaml': 'cases:\n  - file: data.txt\n',
      'tests/fixtures/data.txt': 'not a test extension\n',
      'evidgate.suites.yaml': 'suites:\n  - slug: smoke\n    members: [tests/annotated.test.ts]\n',
    });
    const server = await startCountingServer();
    try {
      const result = await runCli(
        ['catalog', 'push', '--root', root, '--dry-run'],
        bareEnv({ EVIDGATE_API_URL: server.url }),
      );

      expect(result.exit).toBe(0);
      expect(result.stderr).toBe('');
      expect(server.hits()).toBe(0);
      const files = [
        'tests/annotated.test.ts',
        'tests/fixtures/data.txt',
        'tests/fixtures/evidgate.cases.yaml',
        'tests/keep.skip.ts',
        'tests/test_x.py',
      ];
      const lines = result.stdout.split('\n').filter((line) => line.length > 0);
      expect(lines[0]).toMatch(/^dry_run files=5 bytes=\d+ suites=1$/);
      expect(
        lines
          .slice(1)
          .filter((line) => line.startsWith('file '))
          .map((line) => line.split(' ')[1]),
      ).toEqual(files);
      expect(lines).toContain(
        'suites_manifest evidgate.suites.yaml bytes=' +
          Buffer.byteLength('suites:\n  - slug: smoke\n    members: [tests/annotated.test.ts]\n'),
      );
      expect(lines).toContain('suite smoke');
      expect(result.stdout).not.toContain('ignored/covered.test.ts');
      expect(result.stdout).not.toContain('tests/drop.skip.ts');
      expect(result.stdout).not.toContain('tests/no-marker.test.ts');
      expect(result.stdout).not.toContain('node_modules');
    } finally {
      await server.close();
    }
  });

  it('agrees with the exact files and contents a real push sends', async () => {
    const root = await repo({
      'src/a.test.ts': annotated,
      'src/b.test.ts': "test('plain', () => {});\n",
      'docs/evidgate.cases.yaml': 'cases:\n  - file: helper.md\n',
      'docs/helper.md': 'evidgate.id in a markdown file\n',
      'evidgate.suites.yaml': 'suites:\n  - slug: ci\n',
    });
    const dry = await runCli(['catalog', 'push', '--root', root, '--dry-run'], bareEnv());
    expect(dry.exit).toBe(0);
    const dryPaths = dry.stdout
      .split('\n')
      .filter((line) => line.startsWith('file '))
      .map((line) => line.split(' ')[1]);

    const cache = await tempDir();
    const env = await seededPushEnv(cache, { GITHUB_SHA: 'abcdef0' });
    const stub = stubFetch(() => jsonResponse(200, emptyReport()));
    const pushed = await runCli(['catalog', 'push', '--root', root], env, {
      fetch: stub.fetchImpl,
    });
    expect(pushed.exit).toBe(0);
    expect(stub.calls).toHaveLength(1);
    const body = stub.calls[0]?.json as {
      commit_sha?: string;
      files?: Array<{ path?: string; content?: string }>;
      suites_manifest?: string;
    };
    expect(body.commit_sha).toBe('abcdef0');
    expect(body.files?.map((file) => file.path)).toEqual(dryPaths);
    expect(body.files?.map((file) => file.content)).toEqual(
      dryPaths.map((path) =>
        path === 'src/a.test.ts'
          ? annotated
          : path === 'docs/evidgate.cases.yaml'
            ? 'cases:\n  - file: helper.md\n'
            : 'evidgate.id in a markdown file\n',
      ),
    );
    expect(body.suites_manifest).toBe('suites:\n  - slug: ci\n');
    expect(stub.calls[0]?.request.headers.get('authorization')).toBe(`Bearer ${mintedToken}`);
    expect(stub.calls[0]?.request.headers.get('idempotency-key')).toBeNull();
    expect(new URL(stub.calls[0]?.url ?? '').pathname).toBe(
      `/v1/projects/${project}/case-registrations`,
    );
  });

  it('prints machine-readable dry-run JSON with the same byte count', async () => {
    const root = await repo({
      'a.test.ts': annotated,
      'evidgate.suites.yaml': 'suites:\n  - slug: smoke\n',
    });
    const result = await runCli(
      ['catalog', 'push', '--root', root, '--dry-run', '--json'],
      bareEnv(),
    );

    expect(result.exit).toBe(0);
    expect(result.stderr).toBe('');
    const parsed = JSON.parse(result.stdout) as {
      dry_run: boolean;
      files: Array<{ path: string; bytes: number }>;
      bytes: number;
      suites: string[];
      suites_manifest: { path: string; bytes: number };
    };
    expect(parsed.dry_run).toBe(true);
    expect(parsed.files).toEqual([{ path: 'a.test.ts', bytes: Buffer.byteLength(annotated) }]);
    expect(parsed.suites).toEqual(['smoke']);
    expect(parsed.suites_manifest).toEqual({
      path: 'evidgate.suites.yaml',
      bytes: Buffer.byteLength('suites:\n  - slug: smoke\n'),
    });
    expect(parsed.bytes).toBe(
      parsed.files.reduce((sum, file) => sum + file.bytes, 0) + parsed.suites_manifest.bytes,
    );
  });
});
