// The body `evidgate runs create --origin ci --scripts <dir>` sends for one listed script is
// pinned in `fixtures/script-pins/run-create.json`, and the server's integration tests post
// that same file to the real route.
import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';
import { contentHashOf } from '@evidgate/healing-validator/script-text';

import { scriptFileName, scriptListName, serializeScriptList } from '../scripts/scriptList.js';

import { deriveRunIdempotencyKey } from './runsCreate.js';
import {
  apiCalls,
  capture,
  created,
  invoke,
  manifestHash,
  runsCreateArgv,
  stubDevFetch,
  useRunsCreateSpec,
} from './runsCreate.testing.js';

interface RunCreateBody {
  readonly manifest_id: string;
  readonly origin?: string;
  readonly script_revisions?: readonly {
    readonly script_id: string;
    readonly content_hash: string;
  }[];
}

const golden = new URL('../../../../fixtures/script-pins/run-create.json', import.meta.url);
const scriptId = '22222222-2222-4222-8222-222222222222';
const scriptText = `// evidgate.script: ${scriptId}\nexport {};\n`;

describe('RunsCreate_Contract', () => {
  const { tempDir, devEnv } = useRunsCreateSpec();

  it('RunsCreate_ScriptsFlag_SendsExactlyTheFixtureBody', async () => {
    const expected = JSON.parse(await readFile(golden, 'utf8')) as RunCreateBody;
    const pin = expected.script_revisions?.[0];
    expect(pin).toEqual({ script_id: scriptId, content_hash: contentHashOf(scriptText) });
    expect(expected.origin).toBe('ci');
    const directory = await tempDir();
    await writeFile(
      join(directory, scriptListName),
      serializeScriptList([{ scriptId, contentHash: contentHashOf(scriptText) }]),
    );
    await writeFile(join(directory, scriptFileName(scriptId)), scriptText);
    const stub = stubDevFetch(() => created());
    const out = capture();
    const argv = runsCreateArgv([
      '--manifest-id',
      expected.manifest_id,
      '--manifest-hash',
      manifestHash,
      '--origin',
      'ci',
      '--scripts',
      directory,
    ]);

    await expect(invoke(argv, await devEnv(), out, stub.fetchImpl)).resolves.toBe(0);

    expect(out.stderr.join('')).toBe('');
    expect(out.stdout.join('')).toContain('state=queued');
    const calls = apiCalls(stub);
    expect(calls).toHaveLength(1);
    const body = calls[0]?.body.toString('utf8');
    expect(body).toBe(JSON.stringify(expected));
    expect(calls[0]?.request.headers.get('idempotency-key')).toBe(
      deriveRunIdempotencyKey({
        manifestId: expected.manifest_id,
        manifestHash,
        origin: 'ci',
        pins: expected.script_revisions,
      }),
    );
  });
});
