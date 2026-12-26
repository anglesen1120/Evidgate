// `evidgate scripts verify` over the real command registry: local only, exit 3 with the
// file's own code on a problem, and one summary line otherwise.
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { contentHashOf } from '@evidgate/healing-validator/script-text';

import { main } from '../main.js';
import { scriptFileName, scriptListName, serializeScriptList } from '../scripts/scriptList.js';

import { capture } from './cliSpec.testing.js';

const id = '0198a000-0000-7000-8000-000000000021';
const unlisted = '0198a000-0000-7000-8000-000000000022';

function scriptText(scriptId: string, body = 'it("runs", () => {});\n'): string {
  return `// evidgate.script: ${scriptId}\n${body}`;
}

const env = {
  EVIDGATE_API_URL: 'http://127.0.0.1:9',
  EVIDGATE_PROJECT: '00000000-0000-7000-8000-000000000001',
};

describe('scripts verify command', () => {
  let dir: string;
  let text: string;

  beforeEach(async () => {
    dir = await mkdtemp(join(tmpdir(), 'evidgate-verify-cli-'));
    text = scriptText(id);
    await writeFile(join(dir, scriptFileName(id)), text);
    await writeFile(
      join(dir, scriptListName),
      serializeScriptList([{ scriptId: id, contentHash: contentHashOf(text) }]),
    );
  });

  afterEach(async () => {
    await rm(dir, { recursive: true, force: true });
  });

  async function verify(extra: string[] = [], target: string = dir) {
    const out = capture();
    const argv =
      target.length > 0
        ? ['scripts', 'verify', '--dir', target, ...extra]
        : ['scripts', 'verify', ...extra];
    const code = await main(argv, env, out.io, {
      fetch: () => Promise.reject(new Error('verify must not reach the network')),
    });
    return { code, stdout: out.stdout.join(''), stderr: out.stderr.join('') };
  }

  it('prints one summary line, or one json line with --json, and needs no token', async () => {
    expect(await verify()).toEqual({ code: 0, stdout: 'verified=1\n', stderr: '' });
    expect(await verify(['--json'])).toEqual({ code: 0, stdout: '{"verified":1}\n', stderr: '' });
  });

  it('refuses a changed byte, a CRLF copy, a missing file and an unlisted marker file with their codes', async () => {
    const cases: Array<[string, () => Promise<void>, string]> = [
      [
        'script_changed',
        () => writeFile(join(dir, scriptFileName(id)), scriptText(id, 'it("x", () => {});\n')),
        scriptFileName(id),
      ],
      [
        'script_line_endings',
        () => writeFile(join(dir, scriptFileName(id)), text.replaceAll('\n', '\r\n')),
        scriptFileName(id),
      ],
      ['script_missing', () => rm(join(dir, scriptFileName(id))), scriptFileName(id)],
    ];
    for (const [code, apply, file] of cases) {
      await writeFile(join(dir, scriptFileName(id)), text);
      await apply();
      const out = await verify();
      expect(out.code, code).toBe(3);
      expect(out.stderr, code).toContain(`evidgate: error ${code}:`);
      expect(out.stderr, code).toContain(file);
      expect(out.stderr, code).not.toContain(dir);
      expect(out.stderr, code).not.toContain('it("');
      expect(out.stderr, code).not.toContain('sha256:');
      expect(out.stdout, code).toBe('');
    }
    await writeFile(join(dir, scriptFileName(id)), text);
    await writeFile(join(dir, scriptFileName(unlisted)), scriptText(unlisted));
    const out = await verify();
    expect(out.code).toBe(3);
    expect(out.stderr).toContain('evidgate: error script_unlisted:');
    expect(out.stderr).toContain(scriptFileName(unlisted));
    expect(out.stderr).not.toContain(dir);
    expect(out.stderr).not.toContain('it("');

    await rm(join(dir, scriptFileName(unlisted)));
    expect((await verify()).code).toBe(0);
  });

  it('refuses a bad or missing --dir flag with usage', async () => {
    for (const extra of [[], ['--dir'], ['--dir', '']]) {
      const out = await verify(extra, '');
      expect(out.code, extra.join(' ')).toBe(3);
      expect(out.stderr, extra.join(' ')).toContain('evidgate: error usage:');
    }
  });
});
