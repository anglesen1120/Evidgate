// The test step's script, run by the local node with a stand-in for the project's Playwright.
import { spawnSync } from 'node:child_process';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { useScratchDirectory } from '../scratchDirectory.testing.js';
import { exitCodes, testScript } from './scripts.js';

const scratch = useScratchDirectory();

async function exitOfProjectRun(code: number): Promise<number | null> {
  const project = join(scratch.path(), 'project');
  const playwright = join(project, 'node_modules', '@playwright', 'test');
  await mkdir(playwright, { recursive: true });
  await writeFile(join(playwright, 'package.json'), '{"name":"@playwright/test"}');
  await writeFile(join(playwright, 'cli.js'), `process.exit(${String(code)});`);
  // The container's /tmp is its own; here the reporter shim goes to the scratch directory.
  const script = testScript.replace('/tmp/evidgate-reporter.mjs', join(scratch.path(), 'shim.mjs'));
  const args = ['--input-type=module', '-e', script, '--', project];
  return spawnSync(process.execPath, args, { input: '{}\n' }).status;
}

describe('testScript', () => {
  it('testScript_ProjectRunExitsWithTheMissingPlaywrightCode_IsNotReadAsIt', async () => {
    expect(await exitOfProjectRun(exitCodes.playwrightMissing)).toBe(1);
  });

  it('testScript_ProjectRunExitCode_PassesThrough', async () => {
    expect(await exitOfProjectRun(3)).toBe(3);
  });

  it('testScript_GeneratedReporterShim_PassesTheProducerIdEnvironment', async () => {
    const project = join(scratch.path(), 'shim-project');
    const seen = join(scratch.path(), 'seen-shim.mjs');
    const playwright = join(project, 'node_modules', '@playwright', 'test');
    await mkdir(playwright, { recursive: true });
    await writeFile(join(playwright, 'package.json'), '{"name":"@playwright/test"}');
    await writeFile(
      join(playwright, 'cli.js'),
      `import { readFileSync, writeFileSync } from 'node:fs';
const arg = process.argv.find((value) => value.startsWith('--add-reporter='));
writeFileSync(${JSON.stringify(seen)}, readFileSync(arg.slice('--add-reporter='.length), 'utf8'));
`,
    );
    const shim = join(scratch.path(), 'shim.mjs');
    const script = testScript.replace('/tmp/evidgate-reporter.mjs', shim);
    const result = spawnSync(
      process.execPath,
      ['--input-type=module', '-e', script, '--', project],
      {
        input: '{}\n',
        env: { ...process.env, EVIDGATE_PRODUCER_ID: 'shard-7' },
      },
    );
    expect(result.status).toBe(0);
    const text = await readFile(seen, 'utf8');
    expect(text).toContain('process.env.EVIDGATE_PRODUCER_ID');
    expect(text).toContain('producer_id: id');
  });
});
