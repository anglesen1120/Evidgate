// `artifacts upload --capture-config <path>`: a kind the run's pinned `config.v1` document
// disables is skipped with exit 0 before any token, network or artifact file open; an
// enabled kind uploads unchanged; a bad or foreign config is a usage error (fail closed)
// before any request (contracts/cli.md §12).
import { mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { main } from '../main.js';

import {
  artifactId,
  capture,
  executionKey,
  jsonResponse,
  runId,
  stubFetch,
  useArtifactsUploadSpec,
} from './artifactsUpload.testing.js';

/** A schema-valid `config.v1` document for one run. */
function captureConfigDoc(
  documentRunId: string = runId,
  kinds: Record<string, { capture_enabled: boolean }> = { trace: { capture_enabled: true } },
): Record<string, unknown> {
  return { schema_version: 1, run_id: documentRunId, kinds };
}

/** Writes one capture config under the spec root and returns its path. */
async function writeConfig(root: string, name: string, body: string): Promise<string> {
  const path = join(root, name);
  await writeFile(path, body, 'utf8');
  return path;
}

describe('artifacts upload --capture-config', () => {
  const spec = useArtifactsUploadSpec();
  const { rootDir, evidence, devEnv, happyStore } = spec;

  it('skips_a_disabled_kind_with_zero_requests_and_no_file_open', async () => {
    const root = rootDir();
    const config = await writeConfig(
      root,
      'capture.json',
      JSON.stringify(captureConfigDoc(runId, { trace: { capture_enabled: false } })),
    );
    // A missing file proves the artifact is never opened: the skip happens before the guard.
    const missing = join(root, 'never-opened.zip');
    const store = stubFetch(() => jsonResponse(500, {}));
    const out = capture();

    expect(
      await main(
        [
          'artifacts',
          'upload',
          '--run',
          runId,
          '--file',
          missing,
          '--kind',
          'trace',
          '--execution-key',
          executionKey,
          '--dir',
          root,
          '--capture-config',
          config,
        ],
        devEnv(),
        out.io,
        { fetch: store.fetchImpl },
      ),
    ).toBe(0);

    expect(store.calls).toHaveLength(0);
    expect(store.exchanges).toHaveLength(0);
    expect(out.stdout.join('')).toBe(
      'kind=trace state=skipped reason=capture_disabled file=never-opened.zip\n',
    );
    expect(out.stderr.join('')).toBe('');
  });

  it('skips_a_disabled_kind_in_json_mode_without_requests', async () => {
    const root = rootDir();
    const config = await writeConfig(
      root,
      'capture.json',
      JSON.stringify(captureConfigDoc(runId, { trace: { capture_enabled: false } })),
    );
    const missing = join(root, 'never-opened.zip');
    const store = stubFetch(() => jsonResponse(500, {}));
    const out = capture();

    expect(
      await main(
        [
          'artifacts',
          'upload',
          '--run',
          runId,
          '--file',
          missing,
          '--kind',
          'trace',
          '--execution-key',
          executionKey,
          '--dir',
          root,
          '--capture-config',
          config,
          '--json',
        ],
        devEnv(),
        out.io,
        { fetch: store.fetchImpl },
      ),
    ).toBe(0);

    expect(store.calls).toHaveLength(0);
    expect(store.exchanges).toHaveLength(0);
    expect(JSON.parse(out.stdout.join(''))).toStrictEqual({
      file: 'never-opened.zip',
      kind: 'trace',
      state: 'skipped',
      reason: 'capture_disabled',
    });
  });

  it('skips_a_disabled_kind_that_has_no_static_media_type', async () => {
    const root = rootDir();
    const config = await writeConfig(
      root,
      'capture.json',
      JSON.stringify(captureConfigDoc(runId, { patch: { capture_enabled: false } })),
    );
    const store = stubFetch(() => jsonResponse(500, {}));
    const out = capture();

    expect(
      await main(
        [
          'artifacts',
          'upload',
          '--run',
          runId,
          '--file',
          join(root, 'never-opened.diff'),
          '--kind',
          'patch',
          '--execution-key',
          executionKey,
          '--dir',
          root,
          '--capture-config',
          config,
        ],
        devEnv(),
        out.io,
        { fetch: store.fetchImpl },
      ),
    ).toBe(0);

    expect(store.calls).toHaveLength(0);
    expect(store.exchanges).toHaveLength(0);
    expect(out.stdout.join('')).toBe(
      'kind=patch state=skipped reason=capture_disabled file=never-opened.diff\n',
    );
  });

  it('uploads_an_enabled_kind_unchanged_when_the_config_is_valid', async () => {
    const root = rootDir();
    const file = await evidence();
    const config = await writeConfig(
      root,
      'capture.json',
      JSON.stringify(
        captureConfigDoc(runId, {
          trace: { capture_enabled: true },
          video: { capture_enabled: false },
        }),
      ),
    );
    const store = stubFetch(happyStore());
    const out = capture();

    expect(
      await main(
        [
          'artifacts',
          'upload',
          '--run',
          runId,
          '--file',
          file,
          '--kind',
          'trace',
          '--execution-key',
          executionKey,
          '--dir',
          root,
          '--capture-config',
          config,
        ],
        devEnv(),
        out.io,
        { fetch: store.fetchImpl },
      ),
    ).toBe(0);

    expect(store.calls.length).toBeGreaterThan(0);
    expect(out.stdout.join('')).toBe(
      `artifact_id=${artifactId} state=ready bytes=11 file=trace.zip\n`,
    );
  });

  const refusalCases: ReadonlyArray<{
    readonly label: string;
    readonly body: string;
    readonly message: string;
  }> = [
    {
      label: 'invalid',
      body: JSON.stringify({
        schema_version: 1,
        run_id: runId,
        kinds: { trace: { capture_enabled: 'yes' } },
      }),
      message: 'not a valid config.v1 document',
    },
    {
      label: 'foreign_run',
      body: JSON.stringify(captureConfigDoc('11111111-2222-4333-8444-555555555555')),
      message: 'for a different run than --run',
    },
    { label: 'empty', body: '', message: 'could not be read' },
  ];
  for (const { label, body, message } of refusalCases) {
    it(`refuses_${label}_config_as_a_usage_error_before_any_request`, async () => {
      const root = rootDir();
      const config = await writeConfig(root, `${label}.json`, body);
      const store = stubFetch(() => jsonResponse(500, {}));
      const out = capture();

      expect(
        await main(
          [
            'artifacts',
            'upload',
            '--run',
            runId,
            '--file',
            join(root, 'never-opened.zip'),
            '--kind',
            'trace',
            '--execution-key',
            executionKey,
            '--dir',
            root,
            '--capture-config',
            config,
          ],
          devEnv(),
          out.io,
          { fetch: store.fetchImpl },
        ),
      ).toBe(3);

      expect(store.calls).toHaveLength(0);
      expect(store.exchanges).toHaveLength(0);
      expect(out.stdout.join('')).toBe('');
      expect(out.stderr.join('')).toContain('evidgate: error usage: ');
      expect(out.stderr.join('')).toContain(message);
    });
  }

  it('refuses_a_missing_or_oversize_config_file_before_any_request', async () => {
    const root = rootDir();
    const oversize = await writeConfig(root, 'oversize.json', 'x'.repeat(131_073));
    for (const path of [join(root, 'absent.json'), oversize]) {
      const store = stubFetch(() => jsonResponse(500, {}));
      const out = capture();

      expect(
        await main(
          [
            'artifacts',
            'upload',
            '--run',
            runId,
            '--file',
            join(root, 'never-opened.zip'),
            '--kind',
            'trace',
            '--execution-key',
            executionKey,
            '--dir',
            root,
            '--capture-config',
            path,
          ],
          devEnv(),
          out.io,
          { fetch: store.fetchImpl },
        ),
      ).toBe(3);

      expect(store.calls).toHaveLength(0);
      expect(store.exchanges).toHaveLength(0);
      expect(out.stderr.join('')).toContain('--capture-config could not be read');
    }
  });

  it('empty_capture_config_flag_is_a_usage_error_before_any_request', async () => {
    const root = rootDir();
    const store = stubFetch(() => jsonResponse(500, {}));
    const out = capture();

    expect(
      await main(
        [
          'artifacts',
          'upload',
          '--run',
          runId,
          '--file',
          join(root, 'never-opened.zip'),
          '--kind',
          'trace',
          '--execution-key',
          executionKey,
          '--dir',
          root,
          '--capture-config',
          '',
        ],
        devEnv(),
        out.io,
        { fetch: store.fetchImpl },
      ),
    ).toBe(3);

    expect(store.calls).toHaveLength(0);
    expect(out.stderr.join('')).toContain('--capture-config must be a non-empty path');
  });

  it('refuses_a_directory_capture_config_before_any_request', async () => {
    const root = rootDir();
    const dir = join(root, 'capture-dir');
    await mkdir(dir, { recursive: true });
    const store = stubFetch(() => jsonResponse(500, {}));
    const out = capture();

    expect(
      await main(
        [
          'artifacts',
          'upload',
          '--run',
          runId,
          '--file',
          join(root, 'never-opened.zip'),
          '--kind',
          'trace',
          '--execution-key',
          executionKey,
          '--dir',
          root,
          '--capture-config',
          dir,
        ],
        devEnv(),
        out.io,
        { fetch: store.fetchImpl },
      ),
    ).toBe(3);

    expect(store.calls).toHaveLength(0);
    expect(out.stderr.join('')).toContain('--capture-config could not be read');
  });

  it('reads_a_config_exactly_at_131072_bytes_and_refuses_it_as_invalid_not_oversize', async () => {
    const root = rootDir();
    const atCap = await writeConfig(root, 'at-cap.json', 'x'.repeat(131_072));
    const store = stubFetch(() => jsonResponse(500, {}));
    const out = capture();

    expect(
      await main(
        [
          'artifacts',
          'upload',
          '--run',
          runId,
          '--file',
          join(root, 'never-opened.zip'),
          '--kind',
          'trace',
          '--execution-key',
          executionKey,
          '--dir',
          root,
          '--capture-config',
          atCap,
        ],
        devEnv(),
        out.io,
        { fetch: store.fetchImpl },
      ),
    ).toBe(3);

    expect(store.calls).toHaveLength(0);
    expect(out.stderr.join('')).toContain('--capture-config is not a valid config.v1 document');
  });

  it('compares_the_document_run_id_case_insensitively_and_skips_the_disabled_kind', async () => {
    const root = rootDir();
    const config = await writeConfig(
      root,
      'upper.json',
      JSON.stringify(captureConfigDoc(runId.toUpperCase(), { trace: { capture_enabled: false } })),
    );
    const store = stubFetch(() => jsonResponse(500, {}));
    const out = capture();

    expect(
      await main(
        [
          'artifacts',
          'upload',
          '--run',
          runId,
          '--file',
          join(root, 'never-opened.zip'),
          '--kind',
          'trace',
          '--execution-key',
          executionKey,
          '--dir',
          root,
          '--capture-config',
          config,
        ],
        devEnv(),
        out.io,
        { fetch: store.fetchImpl },
      ),
    ).toBe(0);

    expect(store.calls).toHaveLength(0);
    expect(store.exchanges).toHaveLength(0);
    expect(out.stdout.join('')).toBe(
      'kind=trace state=skipped reason=capture_disabled file=never-opened.zip\n',
    );
  });

  it('repeated_capture_config_flag_is_a_usage_error_before_any_request', async () => {
    const root = rootDir();
    const config = await writeConfig(
      root,
      'capture.json',
      JSON.stringify(captureConfigDoc(runId, { trace: { capture_enabled: false } })),
    );
    const store = stubFetch(() => jsonResponse(500, {}));
    const out = capture();

    expect(
      await main(
        [
          'artifacts',
          'upload',
          '--run',
          runId,
          '--file',
          join(root, 'never-opened.zip'),
          '--kind',
          'trace',
          '--execution-key',
          executionKey,
          '--dir',
          root,
          '--capture-config',
          config,
          '--capture-config',
          config,
        ],
        devEnv(),
        out.io,
        { fetch: store.fetchImpl },
      ),
    ).toBe(3);

    expect(store.calls).toHaveLength(0);
    expect(out.stderr.join('')).toContain('--capture-config may be given only once');
  });
});
