// `evidgate catalog push` report rendering and commit resolution: the human summary,
// conflict/warning/suite lines, exact server report under `--json`, and the commit
// precedence `--commit` > `GITHUB_SHA` > `CI_COMMIT_SHA`.
import { beforeEach, describe, expect, it } from 'vitest';

import { resetSecrets } from '../redact.js';

import { jsonResponse, stubFetch } from './cliSpec.testing.js';
import {
  commitSha,
  conflictReport,
  emptyReport,
  runCli,
  seededPushEnv,
  useCatalogPushSpec,
} from './catalogPush.testing.js';

const annotated = "// evidgate.id c1\ntest('x', () => {});\n";

describe('CatalogPush_Report', () => {
  const { tempDir, repo } = useCatalogPushSpec();

  beforeEach(() => {
    resetSecrets();
  });

  const richReport = () => ({
    cases: {
      entries: [
        { path: 'tests/a.test.ts', result: 'registered', case_id: 'case-1' },
        {
          path: 'tests/b.test.ts',
          result: 'warning',
          code: 'sidecar_conflict',
          message: 'line\nbreak',
        },
      ],
      registered: 2,
      renamed: 0,
      unchanged: 1,
      conflicts: 0,
      warnings: 1,
      missing: 0,
      reactivated: 0,
      revisions: 2,
    },
    suites: [
      {
        slug: 'smoke',
        suite_id: 'suite-1',
        suite_revision_id: 'rev-1',
        revision_no: 1,
        result: 'created',
        warnings: ['name differs'],
      },
    ],
  });

  it('prints counts, warning lines and suite lines for a successful push', async () => {
    const root = await repo({ 'tests/a.test.ts': annotated });
    const env = await seededPushEnv(await tempDir());
    const serverReport = richReport();
    const stub = stubFetch(() => jsonResponse(200, serverReport));
    const result = await runCli(['catalog', 'push', '--root', root, '--commit', commitSha], env, {
      fetch: stub.fetchImpl,
    });

    expect(result.exit).toBe(0);
    expect(result.stderr).toBe('');
    expect(result.stdout).toBe(
      [
        'registered=2 renamed=0 unchanged=1 conflicts=0 warnings=1 missing=0 reactivated=0 revisions=2 suites=1',
        'warning tests/b.test.ts result=warning code=sidecar_conflict message=line\\u000abreak',
        'suite smoke created revision_no=1 suite_id=suite-1 suite_revision_id=rev-1',
        'suite_warning smoke name differs',
        '',
      ].join('\n'),
    );
  });

  it('prints the server report exactly once under --json', async () => {
    const root = await repo({ 'tests/a.test.ts': annotated });
    const env = await seededPushEnv(await tempDir());
    const serverReport = richReport();
    const stub = stubFetch(() => jsonResponse(200, serverReport));
    const result = await runCli(
      ['catalog', 'push', '--root', root, '--commit', commitSha, '--json'],
      env,
      { fetch: stub.fetchImpl },
    );

    expect(result.exit).toBe(0);
    expect(result.stderr).toBe('');
    expect(result.stdout.trim().split('\n')).toHaveLength(1);
    expect(JSON.parse(result.stdout)).toEqual(serverReport);
  });

  it('prints the conflict report once under --json before exiting 3', async () => {
    const root = await repo({ 'tests/a.test.ts': annotated });
    const env = await seededPushEnv(await tempDir());
    const serverReport = conflictReport('tests/a.test.ts');
    const stub = stubFetch(() => jsonResponse(200, serverReport));
    const result = await runCli(
      ['catalog', 'push', '--root', root, '--commit', commitSha, '--json'],
      env,
      { fetch: stub.fetchImpl },
    );

    expect(result.exit).toBe(3);
    expect(result.stderr).toContain('evidgate: error catalog_conflict:');
    expect(JSON.parse(result.stdout)).toEqual(serverReport);
    expect(stub.calls).toHaveLength(1);
  });

  it('names commit order and token scopes in --help', async () => {
    const result = await runCli(['--help'], {});
    expect(result.exit).toBe(0);
    expect(result.stderr).toBe('');
    expect(result.stdout).toContain('catalog push');
    expect(result.stdout).toContain('commits must be pushed in order');
    expect(result.stdout).toContain('case:write');
    expect(result.stdout).toContain('suite:write');
  });

  it('resolves the commit from --commit, GITHUB_SHA, then CI_COMMIT_SHA', async () => {
    const root = await repo({ 'tests/a.test.ts': annotated });
    const cache = await tempDir();
    const env = await seededPushEnv(cache, {
      GITHUB_SHA: '1111111',
      CI_COMMIT_SHA: '2222222',
    });
    const commitOf = (call: { readonly json: unknown } | undefined): unknown => {
      if (call === undefined || typeof call.json !== 'object' || call.json === null) {
        return undefined;
      }
      return 'commit_sha' in call.json ? call.json.commit_sha : undefined;
    };
    const explicit = stubFetch(() => jsonResponse(200, emptyReport()));
    const explicitRun = await runCli(
      ['catalog', 'push', '--root', root, '--commit', '0000000'],
      env,
      { fetch: explicit.fetchImpl },
    );
    expect(explicitRun.exit).toBe(0);
    expect(commitOf(explicit.calls[0])).toBe('0000000');

    const github = stubFetch(() => jsonResponse(200, emptyReport()));
    const githubRun = await runCli(['catalog', 'push', '--root', root], env, {
      fetch: github.fetchImpl,
    });
    expect(githubRun.exit).toBe(0);
    expect(commitOf(github.calls[0])).toBe('1111111');

    const ci = stubFetch(() => jsonResponse(200, emptyReport()));
    const ciRun = await runCli(
      ['catalog', 'push', '--root', root],
      { ...env, GITHUB_SHA: '' },
      { fetch: ci.fetchImpl },
    );
    expect(ciRun.exit).toBe(0);
    expect(commitOf(ci.calls[0])).toBe('2222222');
  });

  it('refuses an invalid non-empty GITHUB_SHA without falling back', async () => {
    const root = await repo({ 'tests/a.test.ts': annotated });
    const env = await seededPushEnv(await tempDir(), {
      GITHUB_SHA: 'NOTHEX',
      CI_COMMIT_SHA: '2222222',
    });
    const result = await runCli(['catalog', 'push', '--root', root], env);
    expect(result.exit).toBe(3);
    expect(result.stderr).toContain('evidgate: error usage:');
  });

  it('uses the 8 MiB route response cap for a large valid report', async () => {
    const root = await repo({ 'tests/a.test.ts': annotated });
    const env = await seededPushEnv(await tempDir());
    const entries = Array.from({ length: 5000 }, (_v, index) => ({
      path: `tests/${'a'.repeat(200)}-${index}.test.ts`,
      result: 'registered',
      case_id: `case-${index}`,
    }));
    const largeReport = {
      cases: {
        entries,
        registered: 5000,
        renamed: 0,
        unchanged: 0,
        conflicts: 0,
        warnings: 0,
        missing: 0,
        reactivated: 0,
        revisions: 5000,
      },
      suites: [],
    };
    expect(Buffer.byteLength(JSON.stringify(largeReport), 'utf8')).toBeGreaterThan(1024 * 1024);
    const stub = stubFetch(() => jsonResponse(200, largeReport));
    const result = await runCli(['catalog', 'push', '--root', root, '--commit', commitSha], env, {
      fetch: stub.fetchImpl,
    });
    expect(result.exit).toBe(0);
    expect(result.stdout).toContain('registered=5000');
  });

  it('refuses a response over the 8 MiB route cap with response_too_large', async () => {
    const root = await repo({ 'tests/a.test.ts': annotated });
    const env = await seededPushEnv(await tempDir());
    const huge = { ...emptyReport(), padding: 'x'.repeat(8 * 1024 * 1024) };
    const stub = stubFetch(() => jsonResponse(200, huge));
    const result = await runCli(['catalog', 'push', '--root', root, '--commit', commitSha], env, {
      fetch: stub.fetchImpl,
    });
    expect(result.exit).toBe(3);
    expect(result.stderr).toContain('evidgate: error response_too_large:');
    expect(stub.calls).toHaveLength(1);
  });

  it('refuses a server report with an unknown entry result or malformed suite', async () => {
    const root = await repo({ 'tests/a.test.ts': annotated });
    const env = await seededPushEnv(await tempDir());
    const badEntry = richReport();
    badEntry.cases.entries[0] = { path: 'x', result: 'mystery', case_id: 'case-1' };
    const entryStub = stubFetch(() => jsonResponse(200, badEntry));
    const entryResult = await runCli(
      ['catalog', 'push', '--root', root, '--commit', commitSha],
      env,
      { fetch: entryStub.fetchImpl },
    );
    expect(entryResult.exit).toBe(3);
    expect(entryResult.stderr).toContain('evidgate: error request_failed:');

    const badSuite = richReport();
    badSuite.suites[0] = {
      slug: 'smoke',
      suite_id: 'suite-1',
      suite_revision_id: 'rev-1',
      revision_no: 1,
      result: 'mystery',
      warnings: [],
    };
    const suiteStub = stubFetch(() => jsonResponse(200, badSuite));
    const suiteResult = await runCli(
      ['catalog', 'push', '--root', root, '--commit', commitSha],
      env,
      { fetch: suiteStub.fetchImpl },
    );
    expect(suiteResult.exit).toBe(3);
    expect(suiteResult.stderr).toContain('evidgate: error request_failed:');
  });
});
