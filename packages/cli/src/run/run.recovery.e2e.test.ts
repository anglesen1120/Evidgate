// What `evidgate run` does after an attempt that recorded no test result, or left some unsent.
import { rm, writeFile } from 'node:fs/promises';
import { createServer } from 'node:net';
import { once } from 'node:events';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { startFakeServer, type FakeServer } from './fakeServer.testing.js';
import {
  cliEnv,
  createProject,
  removeProject,
  runCli,
  runFlags,
  spec,
  startCli,
  testBlock,
  type Project,
} from './project.testing.js';

async function freePort(): Promise<number> {
  const probe = createServer();
  probe.listen(0, '127.0.0.1');
  await once(probe, 'listening');
  const address = probe.address();
  probe.close();
  await once(probe, 'close');
  if (address === null || typeof address === 'string') throw new Error('no port');
  return address.port;
}

const tests = spec(testBlock(1, 'one'), testBlock(2, 'two'), testBlock(3, 'three'));

/** A project whose global setup or web server does `broken` while the file `broken` exists. */
async function breakable(part: 'setup' | 'web', broken: string): Promise<Project> {
  const port = await freePort();
  const hook =
    part === 'setup'
      ? `globalSetup: './setup.mjs',`
      : `webServer: { command: 'node web.mjs', url: 'http://127.0.0.1:${port}' },`;
  const project = await createProject({
    'playwright.config.mjs': `export default { testDir: './e2e', ${hook} };`,
    'setup.mjs': `import { existsSync } from 'node:fs';
      export default async function setup() {
        if (existsSync('broken')) { ${broken} }
      }`,
    'web.mjs': `import { createServer } from 'node:http';
      import { existsSync } from 'node:fs';
      if (existsSync('broken')) { ${broken} }
      createServer((_, response) => response.end('ok')).listen(${port}, '127.0.0.1');`,
    'e2e/a.spec.mjs': tests,
  });
  await writeFile(join(project.root, 'broken'), '');
  return project;
}

let server: FakeServer;
let project: Project;

beforeEach(async () => {
  server = await startFakeServer(3);
});

afterEach(async () => {
  await server.close();
  await removeProject(project);
});

function finished(): number {
  return server.runs[0]?.events.filter((event) => event.type === 'test.finished').length ?? 0;
}

// Each case starts Playwright at least once.
describe('run after a run without results', { timeout: 60_000 }, () => {
  it.each([
    ['setup' as const, `throw new Error('seed database is down');`],
    ['web' as const, 'process.exit(1);'],
  ])('Run_%sFails_RefusesSpoolMissingThenTheSameCommandTests', async (part, broken) => {
    project = await breakable(part, broken);

    const first = await runCli(project, server.url);
    const sent = server.requests.filter((request) => request.path.endsWith('/events'));
    await rm(join(project.root, 'broken'));
    const second = await runCli(project, server.url);

    expect(first.code).toBe(3);
    expect(first.stderr).toContain('evidgate: error spool_missing:');
    expect(sent).toEqual([]);
    expect(second.stderr).not.toContain('evidgate: error');
    expect(second.code).toBe(0);
    expect(server.runs).toHaveLength(1);
    expect(finished()).toBe(3);
  });

  it('Run_InterruptedDuringSetup_TheSameCommandTests', async () => {
    project = await breakable(
      'setup',
      `console.log('IN SETUP'); await new Promise(() => {
      setInterval(() => {}, 1000);
    });`,
    );
    const running = startCli(project, cliEnv(project, server.url), runFlags);
    running.child.stdout?.on('data', (text: string) => {
      if (text.includes('IN SETUP')) running.child.kill('SIGINT');
    });

    const stopped = await running.done;
    await rm(join(project.root, 'broken'));
    const again = await runCli(project, server.url);

    expect(stopped.code).toBe(3);
    expect(stopped.stderr).toContain('evidgate: error interrupted:');
    expect(stopped.stderr).toContain('no test result was recorded');
    expect(again.code).toBe(0);
    expect(server.runs).toHaveLength(1);
    expect(finished()).toBe(3);
  });
});

describe('run with results waiting', { timeout: 60_000 }, () => {
  it('Run_OtherSelection_IsRefusedAndTheSameSelectionStillDelivers', async () => {
    project = await createProject({
      'playwright.config.mjs': `export default { testDir: './e2e' };`,
      'e2e/a.spec.mjs': tests,
    });
    server.faults.events = 'store-then-cut';
    await runCli(project, server.url, ['--grep', 'two'], { EVIDGATE_SEND_DEADLINE: '2s' });
    server.faults.events = undefined;
    server.requests.length = 0;

    const other = await runCli(project, server.url, ['--grep', 'three']);
    const afterOther = server.requests.filter((request) => request.path !== '/v1/ci/token');
    const same = await runCli(project, server.url, ['--grep', 'two']);

    expect(other.code).toBe(3);
    expect(other.stderr).toContain('evidgate: error run_mismatch:');
    expect(other.stderr).toContain('pointer.json');
    expect(afterOther).toEqual([]);
    expect(same.code).toBe(0);
    expect(same.stdout).toContain(`evidgate: resumed run ${server.runs[0]?.id ?? ''} `);
    expect(server.runs).toHaveLength(1);
  });
});

describe('run with unusable local files', { timeout: 60_000 }, () => {
  it('Run_SpoolPathUnderAFile_RefusesSpoolUnsafePath', async () => {
    project = await createProject({ 'playwright.config.mjs': 'export default {};' });

    const outcome = await runCli(project, server.url, [], {
      EVIDGATE_SPOOL_DIR: join(project.root, 'package.json', 'spool'),
    });

    expect(outcome.stderr).toContain('evidgate: error spool_unsafe_path:');
    expect(server.requests).toEqual([]);
  });
});
