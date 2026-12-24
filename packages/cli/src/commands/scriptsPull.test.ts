// `evidgate scripts pull` over the real command registry with a stubbed transport: the bytes
// written, the idempotent second pull, and every refusal that must write nothing.
import {
  lstat,
  mkdtemp,
  readdir,
  readFile,
  rm,
  stat,
  symlink,
  utimes,
  writeFile,
} from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

import { contentHashOf } from '../generate/scriptId.js';
import { main } from '../main.js';
import { resetSecrets } from '../redact.js';
import {
  readScriptList,
  scriptFileName,
  scriptListName,
  serializeScriptList,
} from '../scripts/scriptList.js';

import {
  capture,
  jsonResponse,
  stubFetch,
  type StubCall,
  type StubHarness,
} from './cliSpec.testing.js';

const project = '00000000-0000-7000-8000-000000000001';
const apiToken = ['evg', 'test', 'pull', 'token'].join('_');
const other = '0198a000-0000-7000-8000-000000000099';

function idAt(index: number): string {
  return `0198a000-0000-7000-8000-${String(index).padStart(12, '0')}`;
}

function makeScript(scriptId: string, body = 'it("saves", () => {});\n') {
  const content = `// evidgate.script: ${scriptId}\n${body}`;
  return { scriptId, content, contentHash: contentHashOf(content) };
}

interface ScriptEntry {
  readonly scriptId: string;
  readonly content: string;
  readonly contentHash: string;
  readonly state?: string;
  readonly revision?: 'approved' | 'none';
}

interface FakeApi {
  readonly entries: ScriptEntry[];
  readonly pageLimit: number;
  readonly serverRevision: (scriptId: string) => Response | undefined;
  readonly cursorRepeat: boolean;
  readonly onRequest?: (call: StubCall) => void;
}

function fakeApi(api: FakeApi): StubHarness {
  return stubFetch((call) => {
    api.onRequest?.(call);
    const url = new URL(call.url);
    if (url.pathname === `/v1/projects/${project}/generated-scripts`) {
      if (api.cursorRepeat) {
        return jsonResponse(200, { items: [], next_cursor: 'same' });
      }
      const cursor = url.searchParams.get('cursor');
      const start = cursor === null ? 0 : Number(cursor);
      const page = api.entries.slice(start, start + api.pageLimit).map((entry) => ({
        script_id: entry.scriptId,
        state: entry.state ?? 'active',
        revision_state: entry.revision ?? 'approved',
      }));
      const next =
        start + api.pageLimit < api.entries.length ? String(start + api.pageLimit) : undefined;
      return jsonResponse(200, {
        items: page,
        ...(next === undefined ? {} : { next_cursor: next }),
      });
    }
    const match = /^\/v1\/projects\/[^/]+\/generated-scripts\/([^/]+)\/revision$/.exec(
      url.pathname,
    );
    const scriptId = match?.[1];
    if (scriptId !== undefined) {
      const override = api.serverRevision(scriptId);
      if (override !== undefined) return override;
      const entry = api.entries.find((candidate) => candidate.scriptId === scriptId);
      if (entry === undefined) {
        return jsonResponse(404, {
          error: { code: 'not_found', message: 'no script', request_id: 'r1', retryable: false },
        });
      }
      return jsonResponse(200, {
        content_hash: entry.contentHash,
        approved_at: '2026-12-20T00:00:00Z',
        content: entry.content,
      });
    }
    return jsonResponse(500, {});
  });
}

function env(origin: string): Record<string, string> {
  return { EVIDGATE_API_URL: origin, EVIDGATE_PROJECT: project, EVIDGATE_API_TOKEN: apiToken };
}

async function runPull(
  stub: StubHarness,
  dir: string,
  extra: string[] = [],
): Promise<{ code: number; stdout: string; stderr: string }> {
  const out = capture();
  const code = await main(
    ['scripts', 'pull', '--out', dir, ...extra],
    env('http://127.0.0.1:9'),
    out.io,
    { fetch: stub.fetchImpl, sleep: () => Promise.resolve(), random: () => 0 },
  );
  return { code, stdout: out.stdout.join(''), stderr: out.stderr.join('') };
}

describe('scripts pull command', () => {
  let dir: string;

  beforeEach(async () => {
    resetSecrets();
    dir = await mkdtemp(join(tmpdir(), 'evidgate-pull-cli-'));
  });

  afterEach(async () => {
    await rm(dir, { recursive: true, force: true });
  });

  it('writes the approved files and list, and a second pull changes no byte or mtime', async () => {
    const first = makeScript(idAt(1));
    const second = makeScript(idAt(2));
    const seen: StubCall[] = [];
    const stub = fakeApi({
      entries: [first, second],
      pageLimit: 1,
      serverRevision: () => undefined,
      cursorRepeat: false,
      onRequest: (call) => seen.push(call),
    });
    const out = await runPull(stub, dir);
    expect(out.code).toBe(0);
    expect(await readFile(join(dir, scriptFileName(first.scriptId)), 'utf8')).toBe(first.content);
    expect(await readFile(join(dir, scriptFileName(second.scriptId)), 'utf8')).toBe(second.content);
    expect(JSON.parse(await readFile(join(dir, scriptListName), 'utf8'))).toEqual({
      version: 1,
      scripts: [first, second].map((script) => ({
        script_id: script.scriptId,
        file: scriptFileName(script.scriptId),
        content_hash: script.contentHash,
      })),
    });
    expect(seen.every((call) => call.headers.get('authorization') === `Bearer ${apiToken}`)).toBe(
      true,
    );
    expect(seen.filter((call) => call.url.includes('revision_state=approved'))).toHaveLength(2);
    const past = new Date('2026-01-01T00:00:00Z');
    for (const name of [
      scriptFileName(first.scriptId),
      scriptFileName(second.scriptId),
      scriptListName,
    ]) {
      await utimes(join(dir, name), past, past);
    }
    const before = await readdir(dir);
    const again = await runPull(stub, dir);
    expect(again.code).toBe(0);
    expect(await readdir(dir)).toEqual(before);
    for (const name of [
      scriptFileName(first.scriptId),
      scriptFileName(second.scriptId),
      scriptListName,
    ]) {
      expect((await stat(join(dir, name))).mtime.toISOString(), name).toBe(past.toISOString());
    }
    expect(again.stdout).toBe('pulled=2 written=0 unchanged=2 no_longer_approved=0\n');
    expect(await readFile(join(dir, scriptFileName(first.scriptId)), 'utf8')).toBe(first.content);
  });

  it('reports counts and dropped entries as one json line, keeping dropped files', async () => {
    const kept = makeScript(idAt(1));
    const dropped = makeScript(idAt(2));
    await writeFile(join(dir, scriptFileName(kept.scriptId)), kept.content);
    await writeFile(join(dir, scriptFileName(dropped.scriptId)), dropped.content);
    await writeFile(
      join(dir, scriptListName),
      serializeScriptList([
        { scriptId: kept.scriptId, contentHash: kept.contentHash },
        { scriptId: dropped.scriptId, contentHash: dropped.contentHash },
      ]),
    );
    const stub = fakeApi({
      entries: [kept],
      pageLimit: 100,
      serverRevision: () => undefined,
      cursorRepeat: false,
    });
    const out = await runPull(stub, dir, ['--json']);
    expect(out.code).toBe(0);
    expect(out.stdout).toBe(
      `${JSON.stringify({ pulled: 1, written: 0, unchanged: 1, no_longer_approved: [scriptFileName(dropped.scriptId)] })}\n`,
    );
    expect(await readFile(join(dir, scriptFileName(dropped.scriptId)), 'utf8')).toBe(
      dropped.content,
    );
    expect((await readScriptList(dir))?.scripts).toHaveLength(1);
    expect(out.stderr).toBe('');
  });

  it('refuses a truncated body, a wrong hash, a wrong or missing marker and a second marker, writing nothing', async () => {
    const good = makeScript(idAt(1));
    const cases: Array<[string, () => Response]> = [
      [
        'truncated',
        () =>
          new Response('{"content_hash":"sha256:', {
            status: 200,
            headers: { 'content-type': 'application/json' },
          }),
      ],
      [
        'wrong hash',
        () =>
          jsonResponse(200, {
            content_hash: `sha256:${'0'.repeat(64)}`,
            approved_at: 'x',
            content: good.content,
          }),
      ],
      [
        'wrong marker',
        () =>
          jsonResponse(200, {
            content_hash: contentHashOf(good.content),
            approved_at: 'x',
            content: `// evidgate.script: ${other}\n${good.content.split('\n')[1]}`,
          }),
      ],
      [
        'missing marker',
        () =>
          jsonResponse(200, {
            content_hash: contentHashOf('it("x", () => {});\n'),
            approved_at: 'x',
            content: 'it("x", () => {});\n',
          }),
      ],
      [
        'second marker',
        () => {
          const content = `${good.content}// evidgate.script: ${good.scriptId}\n`;
          return jsonResponse(200, {
            content_hash: contentHashOf(content),
            approved_at: 'x',
            content,
          });
        },
      ],
    ];
    for (const [label, answer] of cases) {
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

  it('replaces a file holding the old listed hash without --force, and refuses a symlink at its name', async () => {
    const old = makeScript(idAt(1), 'it("old", () => {});\n');
    const fresh = makeScript(idAt(1), 'it("new", () => {});\n');
    await writeFile(join(dir, scriptFileName(old.scriptId)), old.content);
    await writeFile(
      join(dir, scriptListName),
      serializeScriptList([{ scriptId: old.scriptId, contentHash: old.contentHash }]),
    );
    const stub = fakeApi({
      entries: [fresh],
      pageLimit: 100,
      serverRevision: () => undefined,
      cursorRepeat: false,
    });
    expect((await runPull(stub, dir)).code).toBe(0);
    expect(await readFile(join(dir, scriptFileName(fresh.scriptId)), 'utf8')).toBe(fresh.content);

    const elsewhere = await mkdtemp(join(tmpdir(), 'evidgate-pull-target-'));
    await rm(join(dir, scriptFileName(fresh.scriptId)));
    await symlink(join(elsewhere, 'target'), join(dir, scriptFileName(fresh.scriptId)));
    const linked = makeScript(idAt(1), 'it("third", () => {});\n');
    const stub2 = fakeApi({
      entries: [linked],
      pageLimit: 100,
      serverRevision: () => undefined,
      cursorRepeat: false,
    });
    const refused = await runPull(stub2, dir);
    expect(refused.code).toBe(3);
    expect(refused.stderr).toContain('evidgate: error script_local_change:');
    expect((await lstat(join(dir, scriptFileName(fresh.scriptId)))).isSymbolicLink()).toBe(true);
    expect(await readdir(elsewhere)).toEqual([]);
    expect((await runPull(stub2, dir, ['--force'])).code).toBe(0);
    expect((await lstat(join(dir, scriptFileName(fresh.scriptId)))).isFile()).toBe(true);
    await rm(elsewhere, { recursive: true, force: true });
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

  it('skips retired scripts and pulls only the named scripts, keeping other entries', async () => {
    const active = makeScript(idAt(1));
    const retired = makeScript(idAt(2));
    const kept = makeScript(idAt(3));
    await writeFile(join(dir, scriptFileName(kept.scriptId)), kept.content);
    await writeFile(
      join(dir, scriptListName),
      serializeScriptList([{ scriptId: kept.scriptId, contentHash: kept.contentHash }]),
    );
    const stub = fakeApi({
      entries: [{ ...active }, { ...retired, state: 'retired' }, kept],
      pageLimit: 100,
      serverRevision: () => undefined,
      cursorRepeat: false,
    });
    const full = await runPull(stub, dir);
    expect(full.code).toBe(0);
    expect((await readScriptList(dir))?.scripts.map((s) => s.scriptId)).toEqual([
      active.scriptId,
      kept.scriptId,
    ]);
    expect(await readdir(dir)).not.toContain(scriptFileName(retired.scriptId));

    const updated = makeScript(idAt(3), 'it("updated", () => {});\n');
    const named = fakeApi({
      entries: [active, updated],
      pageLimit: 100,
      serverRevision: () => undefined,
      cursorRepeat: false,
    });
    const out = await runPull(named, dir, [
      '--script',
      updated.scriptId,
      '--script',
      updated.scriptId.toUpperCase(),
    ]);
    expect(out.code).toBe(0);
    expect(out.stdout).toBe('pulled=1 written=1 unchanged=0 no_longer_approved=0\n');
    const listed = (await readScriptList(dir))?.scripts ?? [];
    expect(listed.map((entry) => entry.scriptId)).toEqual([active.scriptId, updated.scriptId]);
    expect(listed.find((entry) => entry.scriptId === updated.scriptId)?.contentHash).toBe(
      updated.contentHash,
    );
    expect(await readFile(join(dir, scriptFileName(updated.scriptId)), 'utf8')).toBe(
      updated.content,
    );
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
