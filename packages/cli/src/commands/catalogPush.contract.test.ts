// The body `catalog push` sends for one tree is pinned in `fixtures/catalog-push/request.json`,
// and the server's integration tests post that same file to the real route.
import { readFile } from 'node:fs/promises';
import { beforeEach, describe, expect, it } from 'vitest';

import { resetSecrets } from '../redact.js';

import { jsonResponse, stubFetch } from './cliSpec.testing.js';
import { emptyReport, runCli, seededPushEnv, useCatalogPushSpec } from './catalogPush.testing.js';

interface PushBody {
  readonly commit_sha: string;
  readonly files: readonly { readonly path: string; readonly content: string }[];
  readonly suites_manifest: string;
}

const golden = new URL('../../../../fixtures/catalog-push/request.json', import.meta.url);

describe('CatalogPush_Contract', () => {
  const { tempDir, repo } = useCatalogPushSpec();

  beforeEach(() => {
    resetSecrets();
  });

  it('sends exactly the body the server tests post', async () => {
    const expected = JSON.parse(await readFile(golden, 'utf8')) as PushBody;
    const root = await repo({
      ...Object.fromEntries(expected.files.map((file) => [file.path, file.content])),
      'evidgate.suites.yaml': expected.suites_manifest,
      'checkout/helper.ts': 'export const helper = 1;\n',
      'node_modules/dependency/test.ts': '// evidgate.id: ignored\n',
    });
    const env = await seededPushEnv(await tempDir());
    const stub = stubFetch(() => jsonResponse(200, emptyReport()));

    const result = await runCli(
      ['catalog', 'push', '--root', root, '--commit', expected.commit_sha],
      env,
      { fetch: stub.fetchImpl },
    );

    expect(result.stderr).toBe('');
    expect(result.exit).toBe(0);
    expect(stub.calls).toHaveLength(1);
    expect(stub.calls[0]?.json).toEqual(expected);
  });
});
