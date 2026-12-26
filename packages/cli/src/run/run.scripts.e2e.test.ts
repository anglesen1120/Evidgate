// `evidgate run` and the approved scripts it pins: the local origin, the pins sent and
// re-judged before Playwright starts, the draft line, the resume key and legacy pointers.
import { existsSync } from 'node:fs';
import { readFile, readdir, rm, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { contentHashOf } from '@evidgate/healing-validator/script-text';

import { scriptFileName, scriptListName, serializeScriptList } from '../scripts/scriptList.js';

import { mintedToken, startFakeServer, type FakeServer } from './fakeServer.testing.js';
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

const scriptA = '55555555-5555-4555-8555-555555555551';
const draftId = '55555555-5555-4555-8555-555555555552';
const ranBody =
  `const { writeFile } = await import('node:fs/promises'); ` +
  `await writeFile('ran.marker', 'ran');`;
const config = `export default { testDir: './e2e' };`;
const hangingSetup = `import { existsSync } from 'node:fs';
export default async function setup() {
  if (existsSync('hang')) {
    console.log('IN SETUP');
    await new Promise(() => { setInterval(() => {}, 1000); });
  }
}`;

interface Entry {
  readonly id: string;
  readonly text: string;
}

function scriptText(id: string, body = '', caseNo = 1): string {
  return `// evidgate.script: ${id}\n${spec(testBlock(caseNo, 'approved case', body))}`;
}

function approvedFiles(entries: readonly Entry[], base = 'e2e'): Record<string, string> {
  return {
    [`${base}/${scriptListName}`]: serializeScriptList(
      entries.map((entry) => ({ scriptId: entry.id, contentHash: contentHashOf(entry.text) })),
    ),
    ...Object.fromEntries(
      entries.map((entry) => [`${base}/${scriptFileName(entry.id)}`, entry.text]),
    ),
  };
}

let server: FakeServer;
const projects: Project[] = [];

async function project(files: Record<string, string>): Promise<Project> {
  const created = await createProject({ 'playwright.config.mjs': config, ...files });
  projects.push(created);
  return created;
}

function runsRequests(): { readonly key: string | undefined; readonly body: string }[] {
  return server.requests
    .filter((request) => request.path.endsWith('/runs'))
    .map((request) => ({ key: request.key, body: request.body.toString('utf8') }));
}

async function pointerFile(created: Project): Promise<string> {
  const entries = await readdir(created.spoolDir, { recursive: true });
  const found = entries.find((entry) => String(entry).endsWith('pointer.json'));
  if (found === undefined) throw new Error('the spool holds no pointer');
  return join(created.spoolDir, String(found));
}

async function stripDeliveryMembers(created: Project): Promise<void> {
  const path = await pointerFile(created);
  const record = JSON.parse(await readFile(path, 'utf8')) as Record<string, unknown>;
  delete record['origin'];
  delete record['pins'];
  await writeFile(path, JSON.stringify(record));
}

beforeEach(async () => {
  server = await startFakeServer(3);
});

afterEach(async () => {
  await server.close();
  await Promise.all(projects.splice(0).map(removeProject));
});

// Each case starts Playwright at least once.
describe('run with approved scripts', { timeout: 60_000 }, () => {
  it('Run_ApprovedScript_SendsLocalOriginWithItsPin', async () => {
    const text = scriptText(scriptA, ranBody);
    const created = await project(approvedFiles([{ id: scriptA, text }]));

    const outcome = await runCli(created, server.url);

    expect(outcome.code).toBe(0);
    expect(existsSync(join(created.root, 'ran.marker'))).toBe(true);
    expect(outcome.stderr.split('\n').filter((line) => line.includes('without a pin'))).toEqual([]);
    const runs = runsRequests();
    expect(runs).toHaveLength(1);
    const body = JSON.parse(runs[0]?.body ?? '') as Record<string, unknown>;
    expect(body).toEqual({
      manifest_id: expect.any(String) as unknown,
      origin: 'local',
      script_revisions: [{ script_id: scriptA, content_hash: contentHashOf(text) }],
    });
    expect(Object.keys(body)).toEqual(['manifest_id', 'origin', 'script_revisions']);
    expect(`${outcome.stdout}${outcome.stderr}`).not.toContain(mintedToken);
    expect(`${outcome.stdout}${outcome.stderr}`).not.toContain(contentHashOf(text));
  });

  it('Run_UnlistedMarker_RunsWithoutAPinAndNamesTheDraftOnce', async () => {
    const text = scriptText(draftId, ranBody);
    const created = await project({ 'e2e/draft.spec.ts': text });

    const outcome = await runCli(created, server.url);

    expect(outcome.code).toBe(0);
    expect(existsSync(join(created.root, 'ran.marker'))).toBe(true);
    const lines = outcome.stderr
      .split('\n')
      .filter((line) => line.includes('is not an approved script'));
    expect(lines).toEqual([
      'evidgate: draft.spec.ts is not an approved script; it runs without a pin',
    ]);
    const runs = runsRequests();
    expect(runs).toHaveLength(1);
    const body = JSON.parse(runs[0]?.body ?? '') as Record<string, unknown>;
    expect(body).toEqual({ manifest_id: expect.any(String) as unknown, origin: 'local' });
    expect('script_revisions' in body).toBe(false);
    expect(`${outcome.stdout}${outcome.stderr}`).not.toContain(mintedToken);
    expect(outcome.stderr).not.toContain(created.root);
    expect(outcome.stderr).not.toContain('ran.marker');
    expect(`${outcome.stdout}${outcome.stderr}`).not.toContain(contentHashOf(text));
  });

  it('Run_ListedScriptChangedBeforeSelection_RefusesBeforeAnyRequest', async () => {
    const text = scriptText(scriptA, ranBody);
    const created = await project(approvedFiles([{ id: scriptA, text }]));
    const first = await runCli(created, server.url);
    expect(first.code).toBe(0);
    expect(existsSync(join(created.root, 'ran.marker'))).toBe(true);
    await rm(join(created.root, 'ran.marker'));
    server.requests.length = 0;
    server.runs.length = 0;

    const edited = `${text}// local edit\n`;
    await writeFile(join(created.root, `e2e/${scriptFileName(scriptA)}`), edited);
    const second = await runCli(created, server.url);

    expect(second.code).toBe(3);
    expect(second.stderr).toContain('evidgate: error script_changed:');
    expect(second.stderr).not.toContain(created.root);
    expect(second.stderr).not.toContain('local edit');
    expect(second.stderr).not.toContain(contentHashOf(text));
    expect(server.requests).toEqual([]);
    expect(existsSync(join(created.root, 'ran.marker'))).toBe(false);
  });

  it('Run_ListedScriptEditedAfterSelection_RefusesBeforePlaywrightStarts', async () => {
    const text = scriptText(scriptA, ranBody);
    const created = await project(approvedFiles([{ id: scriptA, text }]));
    const file = join(created.root, `e2e/${scriptFileName(scriptA)}`);
    server.faults.onCreate = async () => {
      await writeFile(file, `${text}// edited after selection\n`);
    };

    const refused = await runCli(created, server.url);

    expect(refused.code).toBe(3);
    expect(refused.stderr).toContain('evidgate: error script_changed:');
    expect(refused.stderr).not.toContain(created.root);
    expect(refused.stderr).not.toContain('edited after selection');
    expect(runsRequests()).toHaveLength(1);
    expect(server.runs).toHaveLength(1);
    expect(server.requests.filter((request) => request.path.endsWith('/events'))).toEqual([]);
    expect(existsSync(join(created.root, 'ran.marker'))).toBe(false);

    // Positive control: the same create hook that leaves the script alone runs Playwright.
    server.requests.length = 0;
    server.runs.length = 0;
    server.faults.onCreate = async () => {
      await writeFile(join(created.root, 'note.txt'), 'untouched');
    };
    const control = await project(approvedFiles([{ id: scriptA, text }]));
    const ran = await runCli(control, server.url);

    expect(ran.code).toBe(0);
    expect(existsSync(join(control.root, 'ran.marker'))).toBe(true);
    expect(runsRequests()).toHaveLength(1);
  });

  it('Run_PinSelectionOver200_RefusesScriptLimitBeforeAnyRequest', async () => {
    const base = '66666666-6666-4666-8666-';
    const entries = (first: number, last: number): Entry[] =>
      Array.from({ length: last - first + 1 }, (_, index) => {
        const id = `${base}${String(first + index).padStart(12, '0')}`;
        return { id, text: scriptText(id, '', first + index) };
      });
    const created = await project({
      ...approvedFiles(entries(1, 200), 'e2e/one'),
      ...approvedFiles(entries(201, 201), 'e2e/two'),
    });

    const outcome = await runCli(created, server.url);

    expect(outcome.code).toBe(3);
    expect(outcome.stderr).toContain('evidgate: error script_limit:');
    expect(outcome.stderr).not.toContain(created.root);
    expect(server.requests).toEqual([]);
    expect(existsSync(join(created.root, 'ran.marker'))).toBe(false);
  });
});

describe('run with a resumable pointer', { timeout: 60_000 }, () => {
  async function interruptInSetup(created: Project): Promise<void> {
    await writeFile(join(created.root, 'hang'), '');
    const running = startCli(created, cliEnv(created, server.url), runFlags);
    running.child.stdout?.on('data', (text: string) => {
      if (text.includes('IN SETUP')) running.child.kill('SIGINT');
    });
    const stopped = await running.done;
    expect(stopped.code).toBe(3);
    expect(stopped.stderr).toContain('evidgate: error interrupted:');
    await rm(join(created.root, 'hang'));
  }

  async function hangingProject(files: Record<string, string>): Promise<Project> {
    const created = await createProject({
      'playwright.config.mjs': `export default { testDir: './e2e', globalSetup: './setup.mjs' };`,
      'setup.mjs': hangingSetup,
      ...files,
    });
    projects.push(created);
    return created;
  }

  it('Run_ResumeAfterInterruptedSetup_SendsTheSamePinsAndKey', async () => {
    const text = scriptText(scriptA, ranBody);
    const created = await hangingProject(approvedFiles([{ id: scriptA, text }]));
    await interruptInSetup(created);

    const outcome = await runCli(created, server.url);

    expect(outcome.code).toBe(0);
    expect(outcome.stderr).not.toContain('the selection changed');
    expect(existsSync(join(created.root, 'ran.marker'))).toBe(true);
    const runs = runsRequests();
    expect(runs).toHaveLength(2);
    expect(runs[1]?.key).toBe(runs[0]?.key);
    expect(runs[1]?.body).toBe(runs[0]?.body);
    expect(JSON.parse(runs[1]?.body ?? '')).toMatchObject({
      origin: 'local',
      script_revisions: [{ script_id: scriptA, content_hash: contentHashOf(text) }],
    });
    expect(server.runs).toHaveLength(1);
    expect(outcome.stdout).toContain(`evidgate: resumed run ${server.runs[0]?.id ?? ''} `);
  });

  it('Run_ChangedPinsAfterInterruptedSetup_StartsANewRunWithANewKey', async () => {
    const text = scriptText(draftId, ranBody);
    const created = await hangingProject({ [`e2e/${scriptFileName(draftId)}`]: text });
    await interruptInSetup(created);
    const first = runsRequests()[0];
    expect(first?.body).not.toContain('script_revisions');
    const firstRun = server.runs[0]?.id ?? '';

    await writeFile(
      join(created.root, `e2e/${scriptListName}`),
      serializeScriptList([{ scriptId: draftId, contentHash: contentHashOf(text) }]),
    );
    const outcome = await runCli(created, server.url);

    expect(outcome.code).toBe(0);
    expect(outcome.stderr).toContain(
      `evidgate: warning: the selection changed, so the unfinished run ${firstRun} is`,
    );
    const runs = runsRequests();
    expect(runs).toHaveLength(2);
    expect(runs[1]?.key).not.toBe(first?.key);
    expect(runs[1]?.key).toMatch(/^[0-9a-f]{64}$/);
    const body = JSON.parse(runs[1]?.body ?? '') as Record<string, unknown>;
    expect(body).toEqual({
      manifest_id: expect.any(String) as unknown,
      origin: 'local',
      script_revisions: [{ script_id: draftId, content_hash: contentHashOf(text) }],
    });
    expect(server.runs).toHaveLength(2);
  });

  it('Run_LegacyPointerWithoutResults_IsNotReplayedUnderItsOldKey', async () => {
    const text = scriptText(scriptA, ranBody);
    const created = await hangingProject(approvedFiles([{ id: scriptA, text }]));
    await interruptInSetup(created);
    const first = runsRequests()[0];
    const firstRun = server.runs[0]?.id ?? '';
    await stripDeliveryMembers(created);

    const outcome = await runCli(created, server.url);

    expect(outcome.code).toBe(0);
    expect(outcome.stderr).toContain(
      `evidgate: warning: the selection changed, so the unfinished run ${firstRun} is`,
    );
    const runs = runsRequests();
    expect(runs).toHaveLength(2);
    expect(runs[1]?.key).not.toBe(first?.key);
    expect(runs[1]?.body).toBe(first?.body);
    expect(server.runs).toHaveLength(2);
  });

  it('Run_LegacyPointerWithRecordedResults_DeliversWithoutRecreatingTheRun', async () => {
    const text = scriptText(scriptA, ranBody);
    const created = await project(approvedFiles([{ id: scriptA, text }]));
    server.faults.events = 'store-then-cut';
    const first = await runCli(created, server.url, [], { EVIDGATE_SEND_DEADLINE: '2s' });

    expect(first.code).toBe(3);
    expect(server.runs).toHaveLength(1);
    const runId = server.runs[0]?.id ?? '';
    await stripDeliveryMembers(created);
    server.faults.events = undefined;

    const outcome = await runCli(created, server.url);

    expect(outcome.code).toBe(0);
    expect(runsRequests()).toHaveLength(1);
    expect(server.runs).toHaveLength(1);
    expect(server.runs[0]?.finalized).toBe(true);
    expect(outcome.stdout).toContain(`evidgate: resumed run ${runId} `);
    expect(`${outcome.stdout}${outcome.stderr}`).not.toContain(mintedToken);
  });
});
