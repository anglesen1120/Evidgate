// A developer's Playwright project in a temp directory, with the installed packages linked in,
// and the built CLI run against it as its own process.
//
// This file is not a spec: the shared Vitest base collects `src/**/*.test.ts` only, and
// tsconfig.json excludes it from the emitting project.
import { spawn, type ChildProcess } from 'node:child_process';
import {
  mkdir,
  mkdtemp,
  readFile,
  readdir,
  realpath,
  rm,
  symlink,
  writeFile,
} from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

import { devToken } from '../commands/devExchange.testing.js';

import { revision } from './fakeServer.testing.js';

const packageDirectory = join(dirname(fileURLToPath(import.meta.url)), '../..');
const modules = join(packageDirectory, '../../node_modules');
export const cliBin = join(packageDirectory, 'dist/bin.js');
export const environmentRevision = '44444444-4444-4444-8444-444444444444';

/** The case id of `member(n)`, as a spec annotates it. */
export function caseId(n: number): string {
  return `22222222-2222-4222-8222-${String(n).padStart(12, '0')}`;
}

/** One test carrying the case id of `member(n)`. */
export function testBlock(n: number, title: string, body = ''): string {
  return (
    `test(${JSON.stringify(title)}, { annotation: { type: 'evidgate.id', ` +
    `description: '${caseId(n)}' } }, async ({}, testInfo) => {\n${body}\n});\n`
  );
}

export function spec(...blocks: readonly string[]): string {
  return `import { expect, test } from '@playwright/test';\n${blocks.join('')}`;
}

export interface Project {
  readonly root: string;
  readonly spoolDir: string;
}

export interface ProjectOptions {
  /** The directory `@playwright/test` links to; the workspace's own when unset. */
  readonly playwright?: string;
  /** `false` leaves the project without installed packages. */
  readonly install?: boolean;
}

export async function createProject(
  files: Readonly<Record<string, string>>,
  options: ProjectOptions = {},
): Promise<Project> {
  const root = await realpath(await mkdtemp(join(tmpdir(), 'evidgate run spec ')));
  const links: Record<string, string> = {
    '@playwright/test': options.playwright ?? join(modules, '@playwright/test'),
    '@evidgate/playwright-reporter': join(packageDirectory, '../adapter-playwright'),
  };
  for (const [name, target] of options.install === false ? [] : Object.entries(links)) {
    await mkdir(dirname(join(root, 'node_modules', name)), { recursive: true });
    await symlink(target, join(root, 'node_modules', name), 'dir');
  }
  for (const [name, text] of Object.entries({ 'package.json': '{"type":"module"}', ...files })) {
    await mkdir(dirname(join(root, name)), { recursive: true });
    await writeFile(join(root, name), text);
  }
  return { root, spoolDir: join(root, 'spool') };
}

export async function removeProject(project: Project): Promise<void> {
  await rm(project.root, { recursive: true, force: true });
}

export function cliEnv(project: Project, apiUrl: string): Record<string, string> {
  return {
    PATH: process.env['PATH'] ?? '',
    HOME: project.root,
    EVIDGATE_API_URL: apiUrl,
    EVIDGATE_PROJECT: 'proj-1',
    EVIDGATE_ENV: 'dev',
    EVIDGATE_DEV_TOKEN: devToken,
    EVIDGATE_SPOOL_DIR: project.spoolDir,
    EVIDGATE_CACHE_DIR: join(project.root, 'cache'),
  };
}

export const runFlags: readonly string[] = [
  'run',
  '--suite-revision',
  revision,
  '--environment-revision-id',
  environmentRevision,
];

export interface Outcome {
  readonly code: number | null;
  readonly stdout: string;
  readonly stderr: string;
}

export interface Running {
  readonly child: ChildProcess;
  readonly done: Promise<Outcome>;
}

export function startCli(
  project: Project,
  env: Readonly<Record<string, string>>,
  args: readonly string[],
): Running {
  const child = spawn(process.execPath, [cliBin, ...args], { cwd: project.root, env });
  let stdout = '';
  let stderr = '';
  child.stdout.setEncoding('utf8').on('data', (text: string) => {
    stdout += text;
  });
  child.stderr.setEncoding('utf8').on('data', (text: string) => {
    stderr += text;
  });
  const done = new Promise<Outcome>((resolve, reject) => {
    child.on('error', reject);
    child.on('close', (code) => resolve({ code, stdout, stderr }));
  });
  return { child, done };
}

export async function runCli(
  project: Project,
  apiUrl: string,
  args: readonly string[] = [],
  env: Readonly<Record<string, string>> = {},
): Promise<Outcome> {
  return startCli(project, { ...cliEnv(project, apiUrl), ...env }, [...runFlags, ...args]).done;
}

/** Every file under `directory` with its text, for leak scans. */
export async function readTree(directory: string): Promise<string> {
  const entries = await readdir(directory, { recursive: true, withFileTypes: true });
  const texts = await Promise.all(
    entries
      .filter((entry) => entry.isFile())
      .map((entry) => readFile(join(entry.parentPath, entry.name), 'utf8')),
  );
  return texts.join('\n');
}
