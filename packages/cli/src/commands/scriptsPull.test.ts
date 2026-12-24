// `evidgate scripts pull` over the real command registry with a stubbed transport: the bytes
// written, the idempotent second pull, and what an update keeps or replaces.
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

import { resetSecrets } from '../redact.js';
import {
  readScriptList,
  scriptFileName,
  scriptListName,
  serializeScriptList,
} from '../scripts/scriptList.js';

import type { StubCall } from './cliSpec.testing.js';
import { apiToken, fakeApi, idAt, makeScript, runPull } from './scriptsPull.testing.js';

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
});
