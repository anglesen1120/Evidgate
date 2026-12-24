// `evidgate catalog push` exit-code contract: every refusal exits 3 (never 1/2), with a
// closed `error.code` on stderr; server scope/validation failures pass through; a 401
// purges the cached token; conflicts print their report before refusing.
import { readdir } from 'node:fs/promises';

import { beforeEach, describe, expect, it } from 'vitest';

import { resetSecrets } from '../redact.js';

import { jsonResponse, stubFetch } from './cliSpec.testing.js';
import {
  bareEnv,
  commitSha,
  conflictReport,
  emptyReport,
  runCli,
  seededPushEnv,
  useCatalogPushSpec,
} from './catalogPush.testing.js';

const annotated = "// evidgate.id c1\ntest('x', () => {});\n";

function expectFailure(
  result: { exit: number; stderr: string; stdout: string },
  code: string,
): void {
  expect(result.exit).toBe(3);
  expect(result.stderr).toContain(`evidgate: error ${code}:`);
}

describe('CatalogPush_ExitCodes', () => {
  const { tempDir, repo } = useCatalogPushSpec();

  beforeEach(() => {
    resetSecrets();
  });

  async function simpleRoot(): Promise<string> {
    return repo({ 'tests/a.test.ts': annotated });
  }

  it.each([
    ['unknown flag', ['catalog', 'push', '--nope'], /usage/],
    ['invalid commit', ['catalog', 'push', '--commit', 'ABCDEF0'], /usage/],
    ['short commit', ['catalog', 'push', '--commit', 'abcdef'], /usage/],
    ['repeated commit', ['catalog', 'push', '--commit', 'abcdef0', '--commit', 'abcdef1'], /usage/],
    ['empty root', ['catalog', 'push', '--root', ''], /usage/],
    ['empty explicit commit', ['catalog', 'push', '--commit', ''], /usage/],
  ])('usage error: %s exits 3', async (_label, argv, code) => {
    const root = await simpleRoot();
    const full = argv.includes('--root') ? argv : [...argv, '--root', root];
    const result = await runCli(full, bareEnv());
    expectFailure(result, 'usage');
    expect(result.exit).toBe(3);
    expect(result.stderr).toMatch(code);
  });

  it('refuses a real push with no commit and never calls the server', async () => {
    const root = await simpleRoot();
    const env = await seededPushEnv(await tempDir(), { EVIDGATE_API_URL: 'https://api.test' });
    const stub = stubFetch(() => jsonResponse(200, emptyReport()));
    const result = await runCli(['catalog', 'push', '--root', root], env, {
      fetch: stub.fetchImpl,
    });
    expectFailure(result, 'usage');
    expect(result.stderr).toContain('missing commit');
    expect(stub.calls).toHaveLength(0);
  });

  it('refuses a dry-run with an invalid explicit commit', async () => {
    const root = await simpleRoot();
    const result = await runCli(
      ['catalog', 'push', '--root', root, '--dry-run', '--commit', 'not-hex!'],
      bareEnv(),
    );
    expectFailure(result, 'usage');
  });

  it('refuses missing configuration and missing token with exit 3', async () => {
    const root = await simpleRoot();
    const noConfig = await runCli(['catalog', 'push', '--root', root, '--commit', commitSha], {});
    expectFailure(noConfig, 'missing_config');

    const noToken = await runCli(
      ['catalog', 'push', '--root', root, '--commit', commitSha],
      bareEnv(),
    );
    expectFailure(noToken, 'missing_config');
  });

  it('refuses an invalid UTF-8 selected file naming the relative path only', async () => {
    const root = await repo({
      'tests/annotated.test.ts': annotated,
      'tests/bad.test.ts': new Uint8Array([
        0x65, 0x76, 0x69, 0x64, 0x67, 0x61, 0x74, 0x65, 0x2e, 0x69, 0x64, 0x20, 0xff,
      ]),
    });
    const env = await seededPushEnv(await tempDir());
    const result = await runCli(['catalog', 'push', '--root', root, '--commit', commitSha], env);
    expectFailure(result, 'catalog_tree_refused');
    expect(result.stderr).toContain('tests/bad.test.ts');
    expect(result.stderr).not.toContain(root);
  });

  it('refuses NUL text, an invalid sidecar and a path with a newline', async () => {
    const nulRoot = await repo({ 'tests/nul.test.ts': 'evidgate.id\u0000' });
    const nul = await runCli(
      ['catalog', 'push', '--root', nulRoot, '--commit', commitSha],
      bareEnv(),
    );
    expectFailure(nul, 'catalog_tree_refused');
    expect(nul.stderr).toContain('tests/nul.test.ts');
    expect(nul.stderr).toContain('NUL');

    const sidecarRoot = await repo({ 'evidgate.cases.yaml': 'cases: [\n' });
    const sidecar = await runCli(
      ['catalog', 'push', '--root', sidecarRoot, '--commit', commitSha],
      bareEnv(),
    );
    expectFailure(sidecar, 'catalog_tree_refused');
    expect(sidecar.stderr).toContain('evidgate.cases.yaml');

    const newlineRoot = await repo({ 'tests/bad\nname.test.ts': annotated });
    const newline = await runCli(
      ['catalog', 'push', '--root', newlineRoot, '--commit', commitSha],
      bareEnv(),
    );
    expectFailure(newline, 'catalog_tree_refused');
    expect(newline.stderr).toContain('\\u000a');
    expect(newline.stderr.split('\n').some((line) => line.includes('bad'))).toBe(true);
  });

  it('prints a conflict report and exits 3 after the success fields', async () => {
    const root = await simpleRoot();
    const env = await seededPushEnv(await tempDir());
    const stub = stubFetch(() => jsonResponse(200, conflictReport('tests/a.test.ts')));
    const result = await runCli(['catalog', 'push', '--root', root, '--commit', commitSha], env, {
      fetch: stub.fetchImpl,
    });
    expectFailure(result, 'catalog_conflict');
    expect(result.stdout).toContain('conflicts=1');
    expect(result.stdout).toContain('conflict tests/a.test.ts result=duplicate_case_id');
    expect(result.stdout).toContain('message=two files declare the same id');
    expect(stub.calls).toHaveLength(1);
  });

  it('passes server error codes through 4xx and non-retryable 5xx and exits 3', async () => {
    const root = await simpleRoot();
    const cases: Array<[number, string, string]> = [
      [403, 'forbidden', 'missing case:write scope'],
      [404, 'not_found', 'project not visible'],
      [409, 'invalid_transition', 'suite is archived'],
      [413, 'payload_too_large', 'body too large'],
      [422, 'request_invalid', 'bad suites manifest'],
      [422, 'empty_tree', 'tree holds no test case'],
      [422, 'incomplete_tree', 'cases would disappear'],
      [422, 'cross_project_member', 'suite member unknown'],
      [503, 'unavailable', 'project sync lock busy'],
    ];
    for (const [status, code, message] of cases) {
      const env = await seededPushEnv(await tempDir());
      const stub = stubFetch(() =>
        jsonResponse(status, {
          error: { code, message, request_id: `req-${status}`, retryable: false },
        }),
      );
      const result = await runCli(['catalog', 'push', '--root', root, '--commit', commitSha], env, {
        fetch: stub.fetchImpl,
      });
      expectFailure(result, code);
      expect(result.stderr).toContain(message);
      expect(result.stderr).toContain(`req-${status}`);
      expect(stub.calls).toHaveLength(1);
    }
  });

  it('purges the cached token after a 401 and exits 3', async () => {
    const root = await simpleRoot();
    const cache = await tempDir();
    const env = await seededPushEnv(cache);
    expect((await readdir(cache)).some((name) => name.startsWith('ci-token.'))).toBe(true);
    const stub = stubFetch(() =>
      jsonResponse(401, {
        error: {
          code: 'unauthorized',
          message: 'token expired',
          request_id: 'r401',
          retryable: false,
        },
      }),
    );
    const result = await runCli(['catalog', 'push', '--root', root, '--commit', commitSha], env, {
      fetch: stub.fetchImpl,
    });
    expectFailure(result, 'unauthorized');
    expect((await readdir(cache)).some((name) => name.startsWith('ci-token.'))).toBe(false);
  });

  it('maps an invalid server success report to request_failed and transport failure to transport', async () => {
    const root = await simpleRoot();
    const env = await seededPushEnv(await tempDir());
    const invalid = stubFetch(() => jsonResponse(200, { cases: {}, suites: [] }));
    const badReport = await runCli(
      ['catalog', 'push', '--root', root, '--commit', commitSha],
      env,
      { fetch: invalid.fetchImpl },
    );
    expectFailure(badReport, 'request_failed');

    let attempts = 0;
    const throwing: typeof fetch = () => {
      attempts += 1;
      return Promise.reject(new TypeError('network down'));
    };
    const transport = await runCli(
      ['catalog', 'push', '--root', root, '--commit', commitSha],
      env,
      { fetch: throwing, sleep: () => Promise.resolve(), random: () => 0 },
    );
    expectFailure(transport, 'transport');
    expect(attempts).toBe(3);
    expect(transport.stderr).not.toContain('network down');
  });
});
