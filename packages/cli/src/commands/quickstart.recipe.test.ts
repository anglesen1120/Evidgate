// The rendered recipes run as shell: a copied template must refuse an unnamed build, state the
// commit and build digest to `runs create`, run the suite with the target environment, and still
// send results when the suite fails. `npx`, `npm` and `git` are stubs that log their arguments.
import { spawnSync } from 'node:child_process';
import { chmod, mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { parse } from 'yaml';

import { renderQuickstart } from './quickstart.js';
import { sampleProject, version } from './quickstart.testing.js';

const commit = '0123456789abcdef0123456789abcdef01234567';
const digest = `sha256:${'ab'.repeat(32)}`;

interface Step {
  readonly id?: string;
  readonly run?: string;
  readonly env?: Record<string, string>;
}

function uploadStep(id: string): Step {
  const workflow = parse(
    renderQuickstart({ format: 'github', project: sampleProject, version }),
  ) as { jobs: { upload: { steps: Step[] } } };
  const step = workflow.jobs.upload.steps.find((candidate) => candidate.id === id);
  if (step === undefined) throw new Error(`no step ${id}`);
  return step;
}

let dir: string;

async function stub(name: string, body: string): Promise<void> {
  const path = join(dir, 'bin', name);
  await writeFile(path, `#!/bin/sh\n${body}\n`);
  await chmod(path, 0o755);
}

function shell(script: string, env: Record<string, string>) {
  return spawnSync('bash', ['-c', script], {
    cwd: dir,
    encoding: 'utf8',
    env: { PATH: `${join(dir, 'bin')}:${process.env.PATH ?? ''}`, ...env },
  });
}

async function readLog(name: string): Promise<string> {
  return readFile(join(dir, name), 'utf8').catch(() => '');
}

beforeEach(async () => {
  dir = await mkdtemp(join(tmpdir(), 'evidgate-recipe-'));
  await mkdir(join(dir, 'bin'));
});

afterEach(async () => {
  await rm(dir, { recursive: true, force: true });
});

describe('quickstart GitHub build step', () => {
  async function build(prepare: () => Promise<void>) {
    await stub('npm', 'exit 0');
    await prepare();
    const output = join(dir, 'output');
    const result = shell(uploadStep('build').run ?? '', { GITHUB_OUTPUT: output });
    return { status: result.status, output: await readLog('output') };
  }

  it('states no digest when the build left no dist directory', async () => {
    const result = await build(async () => {});
    expect(result.status).not.toBe(0);
    expect(result.output).toBe('');
  });

  it('states no digest when the build left an empty dist directory', async () => {
    const result = await build(async () => {
      await mkdir(join(dir, 'dist'));
    });
    expect(result.status).not.toBe(0);
    expect(result.output).toBe('');
  });

  it('states a sha256 digest that changes with the built content', async () => {
    const withContent = (content: string) => async () => {
      await mkdir(join(dir, 'dist'), { recursive: true });
      await writeFile(join(dir, 'dist', 'app.js'), content);
    };
    const first = await build(withContent('one'));
    await rm(join(dir, 'output'));
    const second = await build(withContent('two'));
    expect(first.status).toBe(0);
    expect(first.output).toMatch(/^app_digest=sha256:[0-9a-f]{64}\n$/);
    expect(second.output).toMatch(/^app_digest=sha256:[0-9a-f]{64}\n$/);
    expect(second.output).not.toBe(first.output);
  });

  it('runs the suite with the run id and the default target environment', () => {
    expect(uploadStep('suite').env).toMatchObject({
      EVIDGATE_RUN_ID: '${{ steps.run.outputs.run_id }}',
      EVIDGATE_TARGET_ENV: 'default',
    });
  });
});

describe('quickstart generic script', () => {
  async function run(env: Record<string, string>, suiteExit = 0) {
    await stub(
      'npx',
      [
        'echo "$*" >> npx.log',
        'case "$*" in',
        `  *"manifests upload"*) echo '{"manifest_id":"m-1","manifest_hash":"sha256:00"}' ;;`,
        `  *"runs create"*) echo '{"run_id":"r-1"}' ;;`,
        'esac',
      ].join('\n'),
    );
    await stub('git', `echo ${commit}`);
    await stub(
      'npm',
      `echo "$EVIDGATE_RUN_ID $EVIDGATE_TARGET_ENV" >> npm.log\nexit ${String(suiteExit)}`,
    );
    const script = renderQuickstart({ format: 'generic', project: sampleProject, version });
    const result = shell(script, {
      EVIDGATE_API_URL: 'https://api.evidgate.test',
      EVIDGATE_EXECUTION: 'execution',
      ...env,
    });
    const calls = (await readLog('npx.log')).split('\n').filter((line) => line !== '');
    return { status: result.status, calls, suite: await readLog('npm.log') };
  }

  it('refuses to run without APP_DIGEST, before any CLI call', async () => {
    const result = await run({});
    expect(result.status).not.toBe(0);
    expect(result.calls).toEqual([]);
  });

  it('states the commit and build digest, and runs the suite against the run', async () => {
    const result = await run({ APP_DIGEST: digest });
    expect(result.status).toBe(0);
    expect(result.calls.find((line) => line.includes('runs create'))).toContain(
      `--commit ${commit} --component app=${digest}`,
    );
    expect(result.suite).toBe('r-1 default\n');
  });

  it('sends and finalizes after a failed suite, then exits with its status', async () => {
    const result = await run({ APP_DIGEST: digest }, 7);
    expect(result.status).toBe(7);
    const commands = result.calls.map((line) => /evidgate (\w+ \w+)/.exec(line)?.[1]);
    expect(commands.slice(-3)).toEqual(['events send', 'runs finalize', 'artifacts upload']);
  });
});
