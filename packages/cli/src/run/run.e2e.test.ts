// `evidgate run` end to end: the built CLI as its own process, the developer's installed
// Playwright, and a loopback server.
import { readFile, readdir } from 'node:fs/promises';
import { createServer } from 'node:net';
import { once } from 'node:events';
import { join } from 'node:path';

import { afterEach, describe, expect, it } from 'vitest';

import { devToken } from '../commands/devExchange.testing.js';

import { mintedToken, startFakeServer, type FakeServer } from './fakeServer.testing.js';
import {
  createProject,
  readTree,
  removeProject,
  runCli,
  spec,
  testBlock,
  type Project,
} from './project.testing.js';

const png =
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==';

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

/** Three tests (pass, fail, retry then pass), one attachment, own reporters and a web server. */
async function developerProject(): Promise<Project> {
  const port = await freePort();
  return createProject({
    'playwright.config.mjs': `export default {
      testDir: './e2e',
      retries: 1,
      workers: 1,
      globalSetup: './setup.mjs',
      reporter: [['json', { outputFile: 'own-report.json' }], ['line']],
      webServer: { command: 'node web.mjs', url: 'http://127.0.0.1:${port}', reuseExistingServer: false },
    };`,
    'web.mjs': `import { createServer } from 'node:http';
      createServer((_, response) => response.end('web-ok')).listen(${port}, '127.0.0.1');`,
    'setup.mjs': `import { readFileSync } from 'node:fs';
      export default function setup() {
        console.log('ARGV ' + JSON.stringify(process.argv));
        const shim = process.argv.find((arg) => arg.startsWith('--add-reporter='));
        if (shim) console.log('SHIM ' + readFileSync(shim.slice(15), 'utf8'));
      }`,
    'e2e/a.spec.mjs': spec(
      testBlock(
        1,
        'passes',
        `console.log('CHILDENV ' + JSON.stringify(process.env));
         expect(await (await fetch('http://127.0.0.1:${port}')).text()).toBe('web-ok');
         const { writeFile } = await import('node:fs/promises');
         const file = testInfo.outputPath('shot.png');
         await writeFile(file, Buffer.from('${png}', 'base64'));
         await testInfo.attach('screenshot', { path: file, contentType: 'image/png' });`,
      ),
      testBlock(2, 'fails', 'expect(1).toBe(2);'),
      testBlock(3, 'flaky', 'expect(testInfo.retry).toBe(1);'),
    ),
  });
}

// Each case starts Playwright at least once.
describe('run end to end', { timeout: 60_000 }, () => {
  let server: FakeServer;
  let project: Project;

  afterEach(async () => {
    await server.close();
    await removeProject(project);
  });

  it('Run_ThreeTestsAndAnAttachment_DeliversOneRunAndExitsZero', async () => {
    server = await startFakeServer(3);
    project = await developerProject();

    const outcome = await runCli(project, server.url);

    expect(outcome.stderr).not.toContain('evidgate: error');
    expect(outcome.code).toBe(0);
    expect(server.runs).toHaveLength(1);
    const [run] = server.runs;
    expect(run?.finalized).toBe(true);
    expect(server.uploads).toHaveLength(1);
    expect(outcome.stdout).toContain(
      `evidgate: run ${run?.id ?? ''} tests=3 passed=2 failed=1 ` +
        `events=${String(run?.events.length)} duplicates=0 artifacts=1 origin=local selected=3/3`,
    );
    expect(outcome.stdout).not.toContain('(subset)');
    const create = server.requests.find((request) => request.path.endsWith('/runs'));
    expect(JSON.parse(create?.body.toString('utf8') ?? '{}')).toEqual({
      manifest_id: run?.manifestId,
      origin: 'local',
    });
    // Their reporter wrote its file next to ours.
    const own = await readFile(join(project.root, 'own-report.json'), 'utf8');
    expect(own).toContain('"flaky"');
    const left = await readdir(project.spoolDir, { recursive: true });
    expect(left.filter((path) => path.endsWith('pointer.json') || path.endsWith('.jsonl'))).toEqual(
      [],
    );
  });

  it('Run_ChildEnvArgvOutputAndSpool_CarryNoCredential', async () => {
    server = await startFakeServer(3);
    project = await developerProject();
    server.faults.events = 'store-then-cut';

    const outcome = await runCli(project, server.url, [], { EVIDGATE_SEND_DEADLINE: '2s' });

    const everything = [outcome.stdout, outcome.stderr, await readTree(project.spoolDir)].join(
      '\n',
    );
    expect(everything).toContain('CHILDENV ');
    expect(everything).toContain('ARGV ');
    expect(everything).toContain('SHIM ');
    expect(everything).toContain('pointer');
    for (const secret of [devToken, mintedToken, 'EVIDGATE_DEV_TOKEN', 'X-Amz-Signature']) {
      expect(everything).not.toContain(secret);
    }
  });

  it('Run_NetworkCutMidDrainThenSameCommand_ResumesWithoutASecondEventOrUpload', async () => {
    server = await startFakeServer(3);
    project = await developerProject();
    server.faults.events = 'store-then-cut';

    const first = await runCli(project, server.url, [], { EVIDGATE_SEND_DEADLINE: '2s' });
    const stored = server.runs[0]?.events.length;
    server.faults.events = undefined;
    const second = await runCli(project, server.url);

    expect(first.code).toBe(3);
    expect(first.stderr).toMatch(/transport_failed|deadline_exceeded/);
    expect(second.code).toBe(0);
    expect(second.stdout).toContain(`evidgate: resumed run ${server.runs[0]?.id ?? ''}`);
    expect(server.runs).toHaveLength(1);
    expect(server.runs[0]?.events).toHaveLength(stored ?? -1);
    expect(server.uploads).toHaveLength(1);
    // The tests did not run again.
    expect(second.stdout).not.toContain('CHILDENV ');
  });
});
