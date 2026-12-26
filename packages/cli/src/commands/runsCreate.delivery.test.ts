// `evidgate runs create --origin/--scripts`: the unchanged body and key without the flags,
// the origin and pins with them, the refusals before any token work, and the one comparison
// of the script directory that `scripts verify` also uses.
import { createHash } from 'node:crypto';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';
import { contentHashOf } from '@evidgate/healing-validator/script-text';

import { scriptFileName, scriptListName, serializeScriptList } from '../scripts/scriptList.js';

import { deriveRunIdempotencyKey } from './runsCreate.js';
import {
  apiCalls,
  capture,
  createArgv,
  created,
  invoke,
  keyVersion,
  manifestHash,
  manifestId,
  stubDevFetch,
  stubFetch,
  useRunsCreateSpec,
} from './runsCreate.testing.js';

const scriptId = '44444444-4444-4444-8444-444444444444';
const scriptText = `// evidgate.script: ${scriptId}\nexport const approved = 1;\n`;

function goldenKey(entries: readonly unknown[]): string {
  return createHash('sha256')
    .update(JSON.stringify([keyVersion, manifestHash, manifestId, null, null, ...entries]), 'utf8')
    .digest('hex');
}

describe('runs create delivery', () => {
  const { tempDir, devEnv, ingestEnv } = useRunsCreateSpec();

  async function listedScript(): Promise<{ directory: string; file: string }> {
    const directory = await tempDir();
    await writeFile(
      join(directory, scriptListName),
      serializeScriptList([{ scriptId, contentHash: contentHashOf(scriptText) }]),
    );
    const file = join(directory, scriptFileName(scriptId));
    await writeFile(file, scriptText);
    return { directory, file };
  }

  it('RunsCreate_WithoutDeliveryFlags_SendsTheSameBodyAndKeyBytes', async () => {
    const stub = stubDevFetch(() => created());
    const out = capture();

    await expect(invoke(createArgv(), await devEnv(), out, stub.fetchImpl)).resolves.toBe(0);

    const calls = apiCalls(stub);
    expect(calls).toHaveLength(1);
    expect(calls[0]?.body.toString('utf8')).toBe(`{"manifest_id":"${manifestId}"}`);
    expect(calls[0]?.request.headers.get('idempotency-key')).toBe(goldenKey([]));
  });

  it('RunsCreate_OriginOnly_SendsOriginAndFeedsTheKeyWithoutPins', async () => {
    const stub = stubDevFetch(() => created());
    const out = capture();

    await expect(
      invoke(createArgv(['--origin', 'local']), await devEnv(), out, stub.fetchImpl),
    ).resolves.toBe(0);

    const call = apiCalls(stub)[0];
    expect(call?.body.toString('utf8')).toBe(
      JSON.stringify({ manifest_id: manifestId, origin: 'local' }),
    );
    expect(call?.request.headers.get('idempotency-key')).toBe(goldenKey(['local', []]));
    expect(call?.request.headers.get('idempotency-key')).not.toBe(goldenKey([]));
  });

  it('RunsCreate_ListedScript_SendsOriginAndPinsAndDerivesTheKeyFromBoth', async () => {
    const { directory } = await listedScript();
    const stub = stubDevFetch(() => created());
    const out = capture();

    await expect(
      invoke(
        createArgv(['--origin', 'ci', '--scripts', directory]),
        await devEnv(),
        out,
        stub.fetchImpl,
      ),
    ).resolves.toBe(0);

    const call = apiCalls(stub)[0];
    const pin = { script_id: scriptId, content_hash: contentHashOf(scriptText) };
    expect(call?.body.toString('utf8')).toBe(
      JSON.stringify({ manifest_id: manifestId, origin: 'ci', script_revisions: [pin] }),
    );
    expect(call?.request.headers.get('idempotency-key')).toBe(
      goldenKey(['ci', [[scriptId, pin.content_hash]]]),
    );
    const output = `${out.stdout.join('')}${out.stderr.join('')}`;
    expect(out.stderr.join('')).toBe('');
    expect(output).not.toContain(directory);
    expect(output).not.toContain(pin.content_hash);
    expect(output).not.toContain('evidgate.script');
  });

  it('RunsCreate_EmptyScriptList_SendsOriginAndOmitsScriptRevisions', async () => {
    const directory = await tempDir();
    await writeFile(join(directory, scriptListName), serializeScriptList([]));
    const stub = stubDevFetch(() => created());
    const out = capture();

    await expect(
      invoke(
        createArgv(['--origin', 'ci', '--scripts', directory]),
        await devEnv(),
        out,
        stub.fetchImpl,
      ),
    ).resolves.toBe(0);

    const call = apiCalls(stub)[0];
    expect(call?.body.toString('utf8')).toBe(
      JSON.stringify({ manifest_id: manifestId, origin: 'ci' }),
    );
    expect(call?.request.headers.get('idempotency-key')).toBe(goldenKey(['ci', []]));
  });

  it('RunsCreate_InvalidOrRepeatedDeliveryFlags_AreUsageBeforeAnyTokenWork', async () => {
    const { directory } = await listedScript();
    const cases: ReadonlyArray<{ readonly label: string; readonly argv: readonly string[] }> = [
      { label: '--scripts without --origin', argv: createArgv(['--scripts', directory]) },
      { label: '--origin not ci or local', argv: createArgv(['--origin', 'cloud']) },
      { label: '--origin repeated', argv: createArgv(['--origin', 'ci', '--origin', 'local']) },
      {
        label: '--scripts repeated',
        argv: createArgv(['--origin', 'ci', '--scripts', directory, '--scripts', directory]),
      },
      { label: '--scripts empty', argv: createArgv(['--origin', 'ci', '--scripts', '']) },
    ];

    for (const testCase of cases) {
      const env = await ingestEnv();
      const stub = stubFetch(() => created());
      const out = capture();
      await expect(invoke(testCase.argv, env, out, stub.fetchImpl), testCase.label).resolves.toBe(
        3,
      );
      const text = out.stderr.join('');
      expect(text, testCase.label).toContain('evidgate: error usage: ');
      expect(text, testCase.label).not.toContain(directory);
      expect(text, testCase.label).not.toContain('cloud');
      expect(out.stdout.join(''), testCase.label).toBe('');
      expect(stub.calls, testCase.label).toHaveLength(0);
    }
  });

  it('RunsCreate_ScriptsChangedOrMissing_RefusesBeforeAnyRequest', async () => {
    const { directory, file } = await listedScript();
    const changed = `${scriptText}// local edit\n`;
    await writeFile(file, changed);
    const stub = stubFetch(() => created());
    const out = capture();

    await expect(
      invoke(
        createArgv(['--origin', 'ci', '--scripts', directory]),
        await ingestEnv(),
        out,
        stub.fetchImpl,
      ),
    ).resolves.toBe(3);

    const text = out.stderr.join('');
    expect(text).toContain('evidgate: error script_changed:');
    expect(text).not.toContain(directory);
    expect(text).not.toContain('local edit');
    expect(text).not.toContain(contentHashOf(scriptText));
    expect(out.stdout.join('')).toBe('');
    expect(stub.calls).toHaveLength(0);

    // Positive control: the approved text is accepted and reaches the create.
    await writeFile(file, scriptText);
    const good = stubDevFetch(() => created());
    const goodOut = capture();
    await expect(
      invoke(
        createArgv(['--origin', 'ci', '--scripts', directory]),
        await devEnv(),
        goodOut,
        good.fetchImpl,
      ),
    ).resolves.toBe(0);
    expect(apiCalls(good)).toHaveLength(1);
  });

  it('RunsCreate_ScriptsDirectoryWithoutList_RefusesScriptListInvalid', async () => {
    const directory = await tempDir();
    const stub = stubFetch(() => created());
    const out = capture();

    await expect(
      invoke(
        createArgv(['--origin', 'ci', '--scripts', directory]),
        await ingestEnv(),
        out,
        stub.fetchImpl,
      ),
    ).resolves.toBe(3);

    expect(out.stderr.join('')).toContain('evidgate: error script_list_invalid:');
    expect(stub.calls).toHaveLength(0);
  });

  it('RunsCreate_ScriptListOver200_RefusesBeforeAnyRequest', async () => {
    const directory = await tempDir();
    const scripts = Array.from({ length: 201 }, (_, index) => ({
      scriptId: `44444444-4444-4444-8444-${String(index + 1).padStart(12, '0')}`,
      contentHash: contentHashOf(scriptText),
    }));
    await writeFile(join(directory, scriptListName), serializeScriptList(scripts));
    const stub = stubFetch(() => created());
    const out = capture();

    await expect(
      invoke(
        createArgv(['--origin', 'ci', '--scripts', directory]),
        await ingestEnv(),
        out,
        stub.fetchImpl,
      ),
    ).resolves.toBe(3);

    expect(out.stderr.join('')).toContain('evidgate: error script_list_invalid:');
    expect(out.stderr.join('')).not.toContain(directory);
    expect(stub.calls).toHaveLength(0);
  });

  it('RunsCreate_UnlistedMarkerInScriptsDirectory_RefusesScriptUnlisted', async () => {
    const directory = await tempDir();
    await writeFile(join(directory, scriptListName), serializeScriptList([]));
    const draftId = '44444444-4444-4444-8444-444444444445';
    await writeFile(join(directory, scriptFileName(draftId)), `// evidgate.script: ${draftId}\n`);
    const stub = stubFetch(() => created());
    const out = capture();

    await expect(
      invoke(
        createArgv(['--origin', 'ci', '--scripts', directory]),
        await ingestEnv(),
        out,
        stub.fetchImpl,
      ),
    ).resolves.toBe(3);

    const text = out.stderr.join('');
    expect(text).toContain('evidgate: error script_unlisted:');
    expect(text).toContain(scriptFileName(draftId));
    expect(text).not.toContain(directory);
    expect(stub.calls).toHaveLength(0);
  });

  it('DeriveKey_DeliveryValues_ExtendTheArrayOnlyWithAnOrigin', () => {
    const pin = { script_id: scriptId, content_hash: contentHashOf(scriptText) };
    const plain = deriveRunIdempotencyKey({ manifestId, manifestHash });
    const local = deriveRunIdempotencyKey({ manifestId, manifestHash, origin: 'local' });
    const ci = deriveRunIdempotencyKey({ manifestId, manifestHash, origin: 'ci' });
    const pinned = deriveRunIdempotencyKey({
      manifestId,
      manifestHash,
      origin: 'ci',
      pins: [pin],
    });
    const otherPin = deriveRunIdempotencyKey({
      manifestId,
      manifestHash,
      origin: 'ci',
      pins: [{ ...pin, content_hash: `sha256:${'c'.repeat(64)}` }],
    });

    expect(new Set([plain, local, ci, pinned, otherPin]).size).toBe(5);
  });
});
