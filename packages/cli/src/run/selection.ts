// Which tests this run executes: what `playwright test --list` says for the same arguments,
// so the manifest declares exactly what the run will do.
import { mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';

import { normalizeVariant } from '@evidgate/variant';

import { assertDistinctTests } from '../manifestMapping.js';
import { CliError } from '../errors.js';
import { parsePlaywrightListWithParams, readPlaywrightList } from '../playwrightList.js';

import { runChild } from './childProcess.js';
import { selectScriptFiles } from './scriptMarkers.js';

import type { Io } from '../redact.js';
import type { ListedTest } from '../playwrightList.js';
import type { PlaywrightInstall } from './playwrightLocate.js';
import type { RunArgs } from './runArgs.js';

const maxListOutputChars = 64 * 1024;

export interface Selection {
  /** The arguments of `playwright test`, the same for the listing and the run. */
  readonly testArgs: readonly string[];
  readonly tests: readonly ListedTest[];
  /** Where Playwright resolves attachment paths, and where it writes them. */
  readonly rootDir: string;
  readonly outputDirs: readonly string[];
  /** The selected spec files, absolute and each once. */
  readonly files: readonly string[];
}

export interface SelectionContext {
  readonly install: PlaywrightInstall;
  readonly args: RunArgs;
  readonly cwd: string;
  readonly env: Record<string, string>;
  readonly errorOutput: Io['stderr'];
}

interface Listing {
  readonly text: string;
  readonly rootDir: string;
  readonly outputDirs: readonly string[];
  /** The test files of the report, absolute. */
  readonly files: readonly string[];
}

function nothingSelected(): CliError {
  return new CliError('no test matches the selection', { code: 'script_not_selected' });
}

function field(value: unknown, key: string): unknown {
  if (typeof value !== 'object' || value === null) return undefined;
  const record: Record<string, unknown> = { ...value };
  return record[key];
}

function list(value: unknown): readonly unknown[] {
  return Array.isArray(value) ? value : [];
}

/** Reads what the listing needs beyond the tests, and refuses what a local run cannot do. */
export function readListing(text: string, configPath: string): Listing {
  let report: unknown;
  try {
    report = JSON.parse(text);
  } catch {
    throw new CliError('the Playwright test list is not JSON', { code: 'manifest_invalid_local' });
  }
  const config = field(report, 'config');
  const rootDir = field(config, 'rootDir');
  const root = typeof rootDir === 'string' ? rootDir : dirname(configPath);
  if (field(config, 'shard') !== null && field(config, 'shard') !== undefined) {
    throw new CliError('the Playwright config sets shard, which a local run does not support', {
      code: 'invalid_config',
    });
  }
  const suites = list(field(report, 'suites'));
  const errors = list(field(report, 'errors'));
  const onlyEmpty = errors.every((error) =>
    String(field(error, 'message')).startsWith('Error: No tests found'),
  );
  if (suites.length === 0 && onlyEmpty) throw nothingSelected();
  const outputDirs = new Set<string>([join(root, 'test-results')]);
  for (const project of list(field(config, 'projects'))) {
    const outputDir = field(project, 'outputDir');
    if (typeof outputDir === 'string') outputDirs.add(outputDir);
  }
  const files = suites.flatMap((suite) => {
    const file = field(suite, 'file');
    return typeof file === 'string' ? [resolve(root, file)] : [];
  });
  return { text, rootDir: root, outputDirs: [...outputDirs], files };
}

async function listTests(context: SelectionContext, testArgs: readonly string[]): Promise<Listing> {
  const directory = await mkdtemp(join(tmpdir(), 'evidgate-list-'));
  try {
    let said = '';
    const keep = (text: string): void => {
      said = (said + text).slice(-maxListOutputChars);
    };
    const listed = await runChild({
      args: [context.install.cliPath, 'test', ...testArgs, '--list', '--reporter=json'],
      cwd: context.cwd,
      env: { ...context.env, PLAYWRIGHT_JSON_OUTPUT_NAME: join(directory, 'list.json') },
      output: keep,
      errorOutput: keep,
    });
    if (listed.interrupted) {
      throw new CliError('interrupted before the run was created', { code: 'interrupted' });
    }
    let text: string;
    try {
      text = await readPlaywrightList('list.json', directory);
    } catch {
      context.errorOutput(said);
      throw new CliError('Playwright could not list the tests of this config (see above)', {
        code: 'invalid_config',
      });
    }
    try {
      return readListing(text, context.install.configPath);
    } catch (error) {
      // An empty selection explains itself; anything else needs Playwright's own words.
      if (!(error instanceof CliError && error.code === 'script_not_selected')) {
        context.errorOutput(said);
      }
      throw error;
    }
  } finally {
    await rm(directory, { recursive: true, force: true });
  }
}

/** A Playwright file argument is a pattern, so a path has to be quoted and anchored. */
export function fileFilter(path: string): string {
  return `^${path.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}$`;
}

function parseTests(listing: Listing): readonly ListedTest[] {
  try {
    const tests = parsePlaywrightListWithParams(listing.text, (params) => {
      const variant = normalizeVariant(params);
      return variant.ok ? variant.hash : undefined;
    });
    assertDistinctTests(tests);
    return tests;
  } catch (error) {
    throw localManifestRefusal(error);
  }
}

/** Every refusal of the manifest this command can see has one code; the reason stays. */
export function localManifestRefusal(error: unknown): unknown {
  if (!(error instanceof CliError)) return error;
  return new CliError(error.message, {
    code: 'manifest_invalid_local',
    ...(error.hint === undefined ? {} : { hint: error.hint }),
    ...(error.details === undefined ? {} : { details: error.details }),
  });
}

export async function selectTests(context: SelectionContext): Promise<Selection> {
  const { install, args } = context;
  // `=` keeps a value that starts with `-` a value.
  const testArgs = [
    `--config=${install.configPath}`,
    ...(args.grep === undefined ? [] : [`--grep=${args.grep}`]),
    ...(args.playwrightProject === undefined ? [] : [`--project=${args.playwrightProject}`]),
  ];
  let listing = await listTests(context, testArgs);
  if (args.scripts.length > 0) {
    const files = await selectScriptFiles(listing.files, args.scripts, install.configPath);
    testArgs.push(...files.map(fileFilter));
    listing = await listTests(context, testArgs);
  }
  return {
    testArgs,
    tests: parseTests(listing),
    rootDir: listing.rootDir,
    outputDirs: listing.outputDirs,
    files: [...new Set(listing.files)],
  };
}
