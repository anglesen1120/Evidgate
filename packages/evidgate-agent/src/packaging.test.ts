// What the package ships loads neither the TypeScript compiler nor Playwright, and the packed
// tarball carries no test, testing, key or fixture file.
import { spawnSync } from 'node:child_process';
import { existsSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

import { describe, expect, it } from 'vitest';

const packageDirectory = resolve(dirname(fileURLToPath(import.meta.url)), '..');
const indexUrl = pathToFileURL(join(packageDirectory, 'dist/index.js')).href;
const binUrl = pathToFileURL(join(packageDirectory, 'dist/bin.js')).href;

const forbiddenPackage = /(?:^|\/)(?:typescript|playwright|@playwright\/test)(?:\/|$)/;
const forbiddenPackedPath =
  /(\.(?:test|testing|spec)\.[cm]?[jt]sx?$)|((?:^|\/)(?:tests?|fixtures?|specs?|keys?)\/)|(\.(?:pem|key|p12|pfx|jks)$)|(^src\/)/i;

const loaderSource = [
  'let entries = [];',
  'let port;',
  'export function initialize(data) {',
  '  port = data.port;',
  "  port.on('message', (message) => { if (message === 'dump') port.postMessage(entries); });",
  "  port.postMessage('ready');",
  '}',
  'export async function resolve(specifier, context, nextResolve) {',
  '  const result = await nextResolve(specifier, context);',
  "  entries.push([specifier, result && result.url ? result.url : '']);",
  '  return result;',
  '}',
].join('\n');

function runnerSource(importCode: string): string {
  return [
    "import * as nodeModule from 'node:module';",
    "import { pathToFileURL } from 'node:url';",
    "import { MessageChannel } from 'node:worker_threads';",
    'const entries = [];',
    'const record = (specifier, url) => entries.push([specifier, url]);',
    "if (typeof nodeModule.registerHooks === 'function') {",
    '  nodeModule.registerHooks({',
    '    resolve(specifier, context, nextResolve) {',
    '      const result = nextResolve(specifier, context);',
    "      record(specifier, result && result.url ? result.url : '');",
    '      return result;',
    '    },',
    '  });',
    `  ${importCode}`,
    '} else {',
    `  const loader = ${JSON.stringify(loaderSource)};`,
    '  const { port1, port2 } = new MessageChannel();',
    "  const ready = new Promise((resolve) => port1.once('message', resolve));",
    '  nodeModule.register(',
    "    'data:text/javascript,' + encodeURIComponent(loader),",
    "    pathToFileURL(process.cwd() + '/packaging-runner.mjs').href,",
    '    { data: { port: port2 }, transferList: [port2] },',
    '  );',
    '  await ready;',
    `  ${importCode}`,
    "  const seen = await new Promise((resolve) => { port1.once('message', resolve); port1.postMessage('dump'); });",
    '  entries.push(...seen);',
    '}',
    'process.exitCode = 0;',
    "process.stdout.write('RESULT:' + JSON.stringify(entries) + '\\n');",
  ].join('\n');
}

type ResolvedImport = readonly [specifier: string, url: string];

function recordImports(importCode: string): ResolvedImport[] {
  const result = spawnSync(
    process.execPath,
    ['--input-type=module', '-e', runnerSource(importCode)],
    {
      cwd: packageDirectory,
      encoding: 'utf8',
      timeout: 30_000,
    },
  );
  expect(result.status, result.stderr).toBe(0);
  const line = result.stdout.split('\n').find((candidate) => candidate.startsWith('RESULT:'));
  expect(line, result.stderr).toBeDefined();
  return JSON.parse((line ?? 'RESULT:[]').slice('RESULT:'.length)) as ResolvedImport[];
}

function forbiddenImports(entries: readonly ResolvedImport[]): string[] {
  return entries
    .filter(([specifier, url]) => forbiddenPackage.test(specifier) || forbiddenPackage.test(url))
    .map(([specifier, url]) => `${specifier} -> ${url}`);
}

describe('shipped entry points', () => {
  it('dist/index.js loads without typescript or playwright', () => {
    expect(existsSync(join(packageDirectory, 'dist/index.js'))).toBe(true);
    const entries = recordImports(`await import(${JSON.stringify(indexUrl)});`);

    expect(entries.length).toBeGreaterThan(0);
    expect(entries.some(([, url]) => url === indexUrl)).toBe(true);
    expect(forbiddenImports(entries)).toEqual([]);
  });

  it('dist/bin.js loads without typescript or playwright', () => {
    expect(existsSync(join(packageDirectory, 'dist/bin.js'))).toBe(true);
    const entries = recordImports(`await import(${JSON.stringify(binUrl)});`);

    expect(entries.length).toBeGreaterThan(0);
    expect(entries.some(([, url]) => url === binUrl)).toBe(true);
    expect(forbiddenImports(entries)).toEqual([]);
  });

  it('positive control: the recorder sees typescript when it is imported', () => {
    const entries = recordImports("await import('typescript');");

    expect(forbiddenImports(entries).some((entry) => entry.includes('typescript'))).toBe(true);
  });
});

describe('npm pack', () => {
  function packedPaths(): string[] {
    const result = spawnSync('npm', ['pack', '--dry-run', '--json'], {
      cwd: packageDirectory,
      encoding: 'utf8',
      timeout: 60_000,
    });
    expect(result.status, result.stderr).toBe(0);
    const report = JSON.parse(result.stdout) as { files?: { path: string }[] }[];
    const files = report[0]?.files;
    expect(Array.isArray(files)).toBe(true);
    return (files ?? []).map((file) => file.path);
  }

  it('lists the built entry points and package.json (positive control)', () => {
    const paths = packedPaths();

    expect(paths).toContain('dist/index.js');
    expect(paths).toContain('dist/bin.js');
    expect(paths).toContain('package.json');
  });

  it('lists no test, testing, key or fixture file', () => {
    const paths = packedPaths();

    const offending = paths.filter((path) => forbiddenPackedPath.test(path));
    expect(offending).toEqual([]);
    // Positive control: the filter catches each forbidden shape.
    expect('src/assertion.test.ts').toMatch(forbiddenPackedPath);
    expect('src/assertion.testing.ts').toMatch(forbiddenPackedPath);
    expect('fixtures/contracts/vectors/jobspec.v1/acc.json').toMatch(forbiddenPackedPath);
    expect('dist/agent.key').toMatch(forbiddenPackedPath);
  });
});
