// `runs create --capture-config-out <path>`: the server's `config.v1` document is validated
// against the pinned run id and written atomically with mode 0600, after the run id has
// been printed so a missing or bad document never loses the run (contracts/cli.md §9).
import { chmod, lstat, readFile, stat, symlink, writeFile } from 'node:fs/promises';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import {
  capture,
  createArgv,
  created,
  invoke,
  runId,
  stubDevFetch,
  useRunsCreateSpec,
} from './runsCreate.testing.js';

/** A schema-valid `config.v1` document for one run. */
function captureConfigDoc(
  documentRunId: string = runId,
  kinds: Record<string, { capture_enabled: boolean }> = { trace: { capture_enabled: true } },
): Record<string, unknown> {
  return { schema_version: 1, run_id: documentRunId, kinds };
}

/** A near-cap valid document: ten kinds, each with the maximum 64 redaction rules. */
function largeCaptureConfigDoc(): Record<string, unknown> {
  const kinds: Record<string, unknown> = {};
  for (const kind of [
    'trace',
    'video',
    'screenshot',
    'raw_report',
    'dom_snapshot',
    'a11y_snapshot',
    'patch',
    'ui_hierarchy',
    'requirement_document',
    'requirement_image',
  ]) {
    kinds[kind] = {
      capture_enabled: true,
      redaction_rules: Array.from({ length: 64 }, () => ({
        rule_type: 'header',
        name_pattern: 'a'.repeat(128),
      })),
    };
  }
  return { schema_version: 1, run_id: runId, kinds };
}

describe('runs create --capture-config-out', () => {
  const { devEnv, tempDir } = useRunsCreateSpec();

  it('capture_config_out_written_0600_with_server_document', async () => {
    const env = await devEnv();
    const outPath = join(await tempDir(), 'capture-config.json');
    const doc = captureConfigDoc();
    const stub = stubDevFetch(() => created({ config: doc }));
    const out = capture();

    await expect(
      invoke(createArgv(['--capture-config-out', outPath]), env, out, stub.fetchImpl),
    ).resolves.toBe(0);

    expect((await stat(outPath)).mode & 0o777).toBe(0o600);
    const text = await readFile(outPath, 'utf8');
    expect(text).toBe(JSON.stringify(doc));
    expect(out.stdout.join('')).toContain(`run_id=${runId}`);
  });

  it('capture_config_out_holds_a_large_document_through_the_bounded_response', async () => {
    const env = await devEnv();
    const outPath = join(await tempDir(), 'large-capture-config.json');
    const doc = largeCaptureConfigDoc();
    const size = Buffer.byteLength(JSON.stringify(doc), 'utf8');
    expect(size).toBeGreaterThan(90_000);
    expect(size).toBeLessThanOrEqual(131_072);
    const stub = stubDevFetch(() => created({ config: doc }));
    const out = capture();

    await expect(
      invoke(createArgv(['--capture-config-out', outPath]), env, out, stub.fetchImpl),
    ).resolves.toBe(0);

    expect(JSON.parse(await readFile(outPath, 'utf8'))).toStrictEqual(doc);
  });

  const refusalCases: ReadonlyArray<{
    readonly label: string;
    readonly overrides: Record<string, unknown>;
    readonly message: string;
  }> = [
    { label: 'missing', overrides: {}, message: 'carried no valid capture config' },
    {
      label: 'invalid',
      overrides: {
        config: {
          schema_version: 1,
          run_id: runId,
          kinds: { trace: { capture_enabled: 'yes' } },
        },
      },
      message: 'carried no valid capture config',
    },
    {
      label: 'foreign_run',
      overrides: {
        config: captureConfigDoc('11111111-2222-4333-8444-555555555555'),
      },
      message: 'names a different run',
    },
  ];
  for (const { label, overrides, message } of refusalCases) {
    it(`capture_config_out_refuses_${label}_and_keeps_the_printed_run_id`, async () => {
      const env = await devEnv();
      const outPath = join(await tempDir(), `${label}.json`);
      const stub = stubDevFetch(() => created(overrides));
      const out = capture();

      await expect(
        invoke(createArgv(['--capture-config-out', outPath]), env, out, stub.fetchImpl),
      ).resolves.toBe(3);

      expect(out.stdout.join('')).toContain(`run_id=${runId}`);
      expect(out.stderr.join('')).toContain('evidgate: error request_failed: ');
      expect(out.stderr.join('')).toContain(message);
      await expect(stat(outPath)).rejects.toMatchObject({ code: 'ENOENT' });
    });
  }

  it('capture_config_out_refusal_in_json_mode_keeps_the_printed_run', async () => {
    const env = await devEnv();
    const outPath = join(await tempDir(), 'missing.json');
    const stub = stubDevFetch(() => created());
    const out = capture();

    await expect(
      invoke(createArgv(['--json', '--capture-config-out', outPath]), env, out, stub.fetchImpl),
    ).resolves.toBe(3);

    expect(JSON.parse(out.stdout.join(''))).toMatchObject({ run_id: runId });
    expect(out.stderr.join('')).toContain('carried no valid capture config');
  });

  it('capture_config_out_write_failure_reports_write_failed_after_printing_run_id', async () => {
    const env = await devEnv();
    const outPath = join(await tempDir(), 'missing-dir', 'capture-config.json');
    const stub = stubDevFetch(() => created({ config: captureConfigDoc() }));
    const out = capture();

    await expect(
      invoke(createArgv(['--capture-config-out', outPath]), env, out, stub.fetchImpl),
    ).resolves.toBe(3);

    expect(out.stdout.join('')).toContain(`run_id=${runId}`);
    expect(out.stderr.join('')).toContain('evidgate: error write_failed: ');
  });

  it('capture_config_out_empty_path_is_a_usage_error_before_any_request', async () => {
    const env = await devEnv();
    const stub = stubDevFetch(() => created());
    const out = capture();

    await expect(
      invoke(createArgv(['--capture-config-out', '']), env, out, stub.fetchImpl),
    ).resolves.toBe(3);

    expect(stub.calls).toHaveLength(0);
    expect(out.stderr.join('')).toContain('--capture-config-out must be a non-empty path');
    expect(out.stderr.join('')).toContain('evidgate: error usage: ');
  });

  it('create_without_capture_config_out_succeeds_when_the_answer_has_no_config', async () => {
    const env = await devEnv();
    const stub = stubDevFetch(() => created());
    const out = capture();

    await expect(invoke(createArgv(), env, out, stub.fetchImpl)).resolves.toBe(0);
    expect(out.stdout.join('')).toContain(`run_id=${runId}`);
  });

  it('capture_config_out_replaces_a_symlink_without_touching_its_target', async () => {
    const env = await devEnv();
    const root = await tempDir();
    const victim = join(root, 'victim.txt');
    await writeFile(victim, 'keep-me', 'utf8');
    const outPath = join(root, 'capture-config.json');
    await symlink(victim, outPath);
    const doc = captureConfigDoc();
    const stub = stubDevFetch(() => created({ config: doc }));
    const out = capture();

    await expect(
      invoke(createArgv(['--capture-config-out', outPath]), env, out, stub.fetchImpl),
    ).resolves.toBe(0);

    const stats = await lstat(outPath);
    expect(stats.isSymbolicLink()).toBe(false);
    expect(stats.isFile()).toBe(true);
    expect(stats.mode & 0o777).toBe(0o600);
    expect(await readFile(victim, 'utf8')).toBe('keep-me');
    expect(JSON.parse(await readFile(outPath, 'utf8'))).toStrictEqual(doc);
  });

  it('capture_config_out_replaces_an_existing_world_readable_file_with_0600', async () => {
    const env = await devEnv();
    const outPath = join(await tempDir(), 'existing.json');
    await writeFile(outPath, '{"old":true}', 'utf8');
    await chmod(outPath, 0o644);
    const doc = captureConfigDoc();
    const stub = stubDevFetch(() => created({ config: doc }));
    const out = capture();

    await expect(
      invoke(createArgv(['--capture-config-out', outPath]), env, out, stub.fetchImpl),
    ).resolves.toBe(0);

    expect((await stat(outPath)).mode & 0o777).toBe(0o600);
    expect(JSON.parse(await readFile(outPath, 'utf8'))).toStrictEqual(doc);
  });

  it('capture_config_out_directory_path_is_write_failed_after_printing_run_id', async () => {
    const env = await devEnv();
    const dirPath = await tempDir();
    const stub = stubDevFetch(() => created({ config: captureConfigDoc() }));
    const out = capture();

    await expect(
      invoke(createArgv(['--capture-config-out', dirPath]), env, out, stub.fetchImpl),
    ).resolves.toBe(3);

    expect(out.stdout.join('')).toContain(`run_id=${runId}`);
    expect(out.stderr.join('')).toContain('evidgate: error write_failed: ');
    expect((await stat(dirPath)).isDirectory()).toBe(true);
  });

  it('capture_config_out_with_a_control_character_is_a_usage_error_before_any_request', async () => {
    const env = await devEnv();
    const stub = stubDevFetch(() => created({ config: captureConfigDoc() }));
    const out = capture();

    await expect(
      invoke(
        createArgv(['--capture-config-out', join('bad', 'line\n.json')]),
        env,
        out,
        stub.fetchImpl,
      ),
    ).resolves.toBe(3);

    expect(stub.calls).toHaveLength(0);
    expect(out.stderr.join('')).toContain('--capture-config-out must be a non-empty path');
  });

  it('capture_config_out_repeated_flag_is_a_usage_error_before_any_request', async () => {
    const env = await devEnv();
    const outPath = join(await tempDir(), 'capture.json');
    const stub = stubDevFetch(() => created({ config: captureConfigDoc() }));
    const out = capture();

    await expect(
      invoke(
        createArgv(['--capture-config-out', outPath, '--capture-config-out', `${outPath}.2`]),
        env,
        out,
        stub.fetchImpl,
      ),
    ).resolves.toBe(3);

    expect(stub.calls).toHaveLength(0);
    expect(out.stderr.join('')).toContain('--capture-config-out may be given only once');
  });
});
