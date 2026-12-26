// What `evidgate scripts pull` refuses: every case leaves the directory as it was and prints no
// script text, path outside it or token.
import { mkdtemp, readdir, readFile, rm, symlink, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { contentHashOf } from '@evidgate/healing-validator/script-text';

import { main } from '../main.js';
import { resetSecrets } from '../redact.js';
import { scriptFileName, scriptListName, serializeScriptList } from '../scripts/scriptList.js';

import { capture, jsonResponse } from './cliSpec.testing.js';
import {
  apiToken,
  env,
  fakeApi,
  idAt,
  makeScript,
  other,
  project,
  runPull,
} from './scriptsPull.testing.js';

describe('scripts pull refusals', () => {
  let dir: string;

  beforeEach(async () => {
    resetSecrets();
    dir = await mkdtemp(join(tmpdir(), 'evidgate-pull-cli-'));
  });

  afterEach(async () => {
    await rm(dir, { recursive: true, force: true });
  });

  it('refuses a truncated body, a wrong hash, a wrong or missing marker and a second marker, writing nothing', async () => {
    const good = makeScript(idAt(1));
    // Each text answer carries its own true hash, so only the named check can refuse it.
    const revision = (content: string, contentHash = contentHashOf(content)): Response =>
      jsonResponse(200, { content_hash: contentHash, approved_at: 'x', content });
    const truncated = new Response('{"content_hash":"sha256:', {
      status: 200,
      headers: { 'content-type': 'application/json' },
    });
    const cases: Array<[label: string, answer: () => Response, reason: string]> = [
      ['truncated', () => truncated, ''],
      [
        'wrong hash',
        () => revision(good.content, `sha256:${'0'.repeat(64)}`),
        'text does not match its content hash',
      ],
      [
        'wrong marker',
        () => revision(`// evidgate.script: ${other}\nit("x", () => {});\n`),
        'does not start with its own marker line',
      ],
      [
        'missing marker',
        () => revision('it("x", () => {});\n'),
        'does not start with its own marker line',
      ],
      [
        'second marker',
        () => revision(`${good.content}// evidgate.script: ${good.scriptId}\n`),
        'carries more than one marker line',
      ],
    ];
    for (const [label, answer, reason] of cases) {
      const target = await mkdtemp(join(tmpdir(), 'evidgate-pull-bad-'));
      try {
        const stub = fakeApi({
          entries: [good],
          pageLimit: 100,
          serverRevision: () => answer(),
          cursorRepeat: false,
        });
        const out = await runPull(stub, target);
        expect(out.code, label).toBe(3);
        expect(out.stderr, label).toContain('evidgate: error script_download_invalid:');
        expect(out.stderr, label).toContain(reason);
        expect(await readdir(target), label).toEqual([]);
      } finally {
        await rm(target, { recursive: true, force: true });
      }
    }
    const positive = fakeApi({
      entries: [good],
      pageLimit: 100,
      serverRevision: () => undefined,
      cursorRepeat: false,
    });
    expect((await runPull(positive, dir)).code).toBe(0);
    expect(await readdir(dir)).toHaveLength(2);
  });

  it('keeps a server refusal code and names the script in the message', async () => {
    const good = makeScript(idAt(1));
    const stub = fakeApi({
      entries: [good],
      pageLimit: 100,
      cursorRepeat: false,
      serverRevision: () =>
        jsonResponse(409, {
          error: {
            code: 'generated_script_not_approved',
            message: 'no approved revision',
            request_id: 'r9',
            retryable: false,
          },
        }),
    });
    const out = await runPull(stub, dir);
    expect(out.code).toBe(3);
    expect(out.stderr).toContain('evidgate: error generated_script_not_approved:');
    expect(out.stderr).toContain(good.scriptId);
    expect(await readdir(dir)).toEqual([]);
  });

  it('refuses a symlink, a missing directory or a file as --out', async () => {
    const good = makeScript(idAt(1));
    const stub = fakeApi({
      entries: [good],
      pageLimit: 100,
      serverRevision: () => undefined,
      cursorRepeat: false,
    });
    const real = await mkdtemp(join(tmpdir(), 'evidgate-pull-real-'));
    const link = `${join(tmpdir(), 'evidgate-pull-link-')}${process.pid}`;
    await symlink(real, link);
    const plain = join(real, 'file.txt');
    await writeFile(plain, 'x');
    try {
      for (const target of [link, `${link}/`, join(real, 'missing'), plain]) {
        const out = await runPull(stub, target);
        expect(out.code, target).toBe(3);
        expect(out.stderr, target).toContain('evidgate: error write_failed:');
      }
      expect(await readdir(real)).toEqual(['file.txt']);
      expect(await runPull(stub, real, ['--script', good.scriptId])).toMatchObject({ code: 0 });
    } finally {
      await rm(link, { force: true });
      await rm(real, { recursive: true, force: true });
    }
  });

  it('refuses a list with a path, an unknown member or a changed local file, before any write', async () => {
    const good = makeScript(idAt(1));
    const stub = fakeApi({
      entries: [good],
      pageLimit: 100,
      serverRevision: () => undefined,
      cursorRepeat: false,
    });
    const pathList = JSON.stringify({
      version: 1,
      scripts: [
        { script_id: good.scriptId, file: '../escape.spec.ts', content_hash: good.contentHash },
      ],
    });
    await writeFile(join(dir, scriptListName), pathList);
    const before = (await readdir(dir)).sort();
    const badList = await runPull(stub, dir);
    expect(badList.code).toBe(3);
    expect(badList.stderr).toContain('evidgate: error script_list_invalid:');
    expect((await readdir(dir)).sort()).toEqual(before);

    await writeFile(
      join(dir, scriptListName),
      JSON.stringify({
        version: 1,
        scripts: [
          {
            script_id: good.scriptId,
            file: scriptFileName(good.scriptId),
            content_hash: good.contentHash,
            note: 'x',
          },
        ],
      }),
    );
    expect((await runPull(stub, dir)).stderr).toContain('evidgate: error script_list_invalid:');

    await writeFile(
      join(dir, scriptListName),
      serializeScriptList([{ scriptId: good.scriptId, contentHash: good.contentHash }]),
    );
    const edited = `// evidgate.script: ${good.scriptId}\nit("edited", () => {});\n`;
    await writeFile(join(dir, scriptFileName(good.scriptId)), edited);
    const refused = await runPull(stub, dir);
    expect(refused.code).toBe(3);
    expect(refused.stderr).toContain('evidgate: error script_local_change:');
    expect(refused.stderr).toContain(scriptFileName(good.scriptId));
    expect(await readFile(join(dir, scriptFileName(good.scriptId)), 'utf8')).toBe(edited);

    const forced = await runPull(stub, dir, ['--force']);
    expect(forced.code).toBe(0);
    expect(await readFile(join(dir, scriptFileName(good.scriptId)), 'utf8')).toBe(good.content);
  });

  it('refuses more than 200 approved scripts, a repeating cursor and keeps the 200 boundary', async () => {
    const many = Array.from({ length: 201 }, (_, index) => makeScript(idAt(index + 1)));
    const stub = fakeApi({
      entries: many,
      pageLimit: 100,
      serverRevision: () => undefined,
      cursorRepeat: false,
    });
    const out = await runPull(stub, dir);
    expect(out.code).toBe(3);
    expect(out.stderr).toContain('evidgate: error script_limit:');
    expect(out.stderr).toContain('201');
    expect(out.stderr).toContain('--script');
    expect(await readdir(dir)).toEqual([]);

    const twoHundred = fakeApi({
      entries: many.slice(0, 200),
      pageLimit: 100,
      serverRevision: () => undefined,
      cursorRepeat: false,
    });
    expect((await runPull(twoHundred, dir)).code).toBe(0);
    expect(await readdir(dir)).toHaveLength(201);

    const repeatDir = await mkdtemp(join(tmpdir(), 'evidgate-pull-repeat-'));
    try {
      const repeat = fakeApi({
        entries: [],
        pageLimit: 100,
        serverRevision: () => undefined,
        cursorRepeat: true,
      });
      expect((await runPull(repeat, repeatDir)).stderr).toContain(
        'evidgate: error script_download_invalid:',
      );
      expect(await readdir(repeatDir)).toEqual([]);
    } finally {
      await rm(repeatDir, { recursive: true, force: true });
    }
  });

  it('refuses more than 200 named scripts before any request', async () => {
    const stub = fakeApi({
      entries: [],
      pageLimit: 100,
      serverRevision: () => undefined,
      cursorRepeat: false,
    });
    const flags = Array.from({ length: 201 }, (_, index) => ['--script', idAt(index + 1)]).flat();
    const out = await runPull(stub, dir, flags);
    expect(out.code).toBe(3);
    expect(out.stderr).toContain('evidgate: error script_limit:');
    expect(stub.calls).toEqual([]);
  });

  it('refuses a missing token, a non-UUID project and bad flags, and never prints text, path or token', async () => {
    const good = makeScript(idAt(1), 'const secretBody = "do not print me";\n');
    const stub = fakeApi({
      entries: [good],
      pageLimit: 100,
      serverRevision: () => undefined,
      cursorRepeat: false,
    });
    const noToken = capture();
    expect(
      await main(
        ['scripts', 'pull', '--out', dir],
        { EVIDGATE_API_URL: 'http://127.0.0.1:9', EVIDGATE_PROJECT: project },
        noToken.io,
        { fetch: stub.fetchImpl },
      ),
    ).toBe(3);
    expect(noToken.stderr.join('')).toBe(
      'evidgate: error missing_config: missing configuration: EVIDGATE_API_TOKEN\n',
    );
    expect(stub.calls).toEqual([]);

    const badProject = capture();
    expect(
      await main(
        ['scripts', 'pull', '--out', dir],
        { ...env('http://127.0.0.1:9'), EVIDGATE_PROJECT: 'proj-1' },
        badProject.io,
        { fetch: stub.fetchImpl },
      ),
    ).toBe(3);
    expect(badProject.stderr.join('')).toContain('evidgate: error usage:');
    expect(stub.calls).toEqual([]);

    const badLines: string[][] = [
      ['scripts', 'pull'],
      ['scripts', 'pull', '--out'],
      ['scripts', 'pull', '--out', dir, '--out', dir],
      ['scripts', 'pull', '--out', dir, '--script', 'not-a-uuid'],
      ['scripts', 'pull', '--out', dir, '--force', '--force'],
    ];
    for (const line of badLines) {
      const flagsOut = capture();
      expect(
        await main(line, env('http://127.0.0.1:9'), flagsOut.io, { fetch: stub.fetchImpl }),
        line.join(' '),
      ).toBe(3);
      expect(flagsOut.stderr.join(''), line.join(' ')).toContain('evidgate: error usage:');
    }
    expect(stub.calls).toEqual([]);

    const ok = await runPull(stub, dir, ['--json']);
    const all = `${ok.stdout}${ok.stderr}`;
    expect(all).not.toContain('do not print me');
    expect(all).not.toContain(apiToken);
    expect(all).not.toContain(dir);
  });
});
