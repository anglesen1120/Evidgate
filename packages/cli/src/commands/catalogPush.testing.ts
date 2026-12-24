// Shared fixtures for the `catalog push` specs: a temp repository tree, a seeded cached
// token (so a real push takes one request and never exchanges), the success report shape,
// and a request-counting local server for `--dry-run`.
import { once } from 'node:events';
import { createServer, type Server } from 'node:http';
import { mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';

import { afterEach } from 'vitest';

import { writeCachedToken } from '../auth/tokenCache.js';
import { resolveConfig } from '../config.js';
import { main } from '../main.js';

import { capture } from './cliSpec.testing.js';

import type { ExchangeDeps } from '../auth/exchange.js';

/** The project slug the route scopes to. */
export const project = 'proj-1';
/** A 40-hex commit SHA for push tests. */
export const commitSha = '0123456789abcdef0123456789abcdef01234567';
/** The cached producer token the command sends. */
export const mintedToken = 'evg_test_catalog_push_token';
/** The API base used by stubbed pushes. */
export const apiUrl = 'https://api.evidgate.test';

/** Env for a push with no stored token (dry-run or a missing-token refusal). */
export function bareEnv(extra: Record<string, string> = {}): Record<string, string> {
  return {
    EVIDGATE_API_URL: apiUrl,
    EVIDGATE_PROJECT: project,
    ...extra,
  };
}

/** Env plus a fresh cached producer token for a real push (no exchange request). */
export async function seededPushEnv(
  cacheDir: string,
  extra: Record<string, string> = {},
): Promise<Record<string, string>> {
  const env = bareEnv({
    EVIDGATE_CACHE_DIR: cacheDir,
    EVIDGATE_INGEST_TOKEN: 'egt_ingest_secret_value',
    ...extra,
  });
  const config = resolveConfig({ env });
  await writeCachedToken(config, {
    token: mintedToken,
    expiresAt: new Date(Date.now() + 30 * 60_000).toISOString(),
  });
  return env;
}

/** The empty success report the server answers for a push that changes nothing. */
export function emptyReport(): Record<string, unknown> {
  return {
    cases: {
      entries: [],
      registered: 0,
      renamed: 0,
      unchanged: 0,
      conflicts: 0,
      warnings: 0,
      missing: 0,
      reactivated: 0,
      revisions: 0,
    },
    suites: [],
  };
}

/** A report whose one case entry conflicts, so the command prints it and exits 3. */
export function conflictReport(path: string): Record<string, unknown> {
  const report = emptyReport();
  const cases = report['cases'] as Record<string, unknown>;
  cases['entries'] = [
    {
      path,
      result: 'duplicate_case_id',
      code: 'duplicate_case_id',
      message: 'two files declare the same id',
    },
  ];
  cases['conflicts'] = 1;
  return report;
}

/** Runs `main` with captured streams and returns the exit code plus both texts. */
export async function runCli(
  argv: readonly string[],
  env: Readonly<Record<string, string | undefined>>,
  deps: ExchangeDeps = {},
): Promise<{ readonly exit: number; readonly stdout: string; readonly stderr: string }> {
  const captured = capture();
  const exit = await main([...argv], env, captured.io, deps);
  return {
    exit,
    stdout: captured.stdout.join(''),
    stderr: captured.stderr.join(''),
  };
}

export interface CountingServer {
  readonly url: string;
  readonly hits: () => number;
  readonly close: () => Promise<void>;
}

/** A real local TCP server that counts any request and answers 500 if one arrives. */
export async function startCountingServer(): Promise<CountingServer> {
  let hits = 0;
  const server: Server = createServer((_request, response) => {
    hits += 1;
    response.writeHead(500, { 'content-type': 'application/json' });
    response.end('{"error":{"code":"unavailable","message":"unexpected request"}}');
  });
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  const address = server.address();
  if (address === null || typeof address === 'string') {
    throw new Error('expected a TCP address');
  }
  return {
    url: `http://127.0.0.1:${address.port}`,
    hits: () => hits,
    close: async () => {
      const closed = once(server, 'close');
      server.close();
      server.closeAllConnections();
      await closed;
    },
  };
}

/** Per-test temp roots and a repository writer, cleaned up after each spec. */
export function useCatalogPushSpec(prefix = 'evidgate-catalog-push-') {
  const dirs: string[] = [];
  afterEach(async () => {
    for (const dir of dirs.splice(0)) {
      await rm(dir, { recursive: true, force: true });
    }
  });

  async function tempDir(): Promise<string> {
    const dir = await mkdtemp(join(tmpdir(), prefix));
    dirs.push(dir);
    return dir;
  }

  /** Writes `files` (repository-relative path to text or bytes) under a temp root. */
  async function repo(files: Readonly<Record<string, string | Uint8Array>>): Promise<string> {
    const root = await tempDir();
    for (const [relative, content] of Object.entries(files)) {
      const target = join(root, relative);
      await mkdir(dirname(target), { recursive: true });
      await writeFile(target, content);
    }
    return root;
  }

  return { tempDir, repo };
}
