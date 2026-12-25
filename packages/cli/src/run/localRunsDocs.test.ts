// The local-run quickstart must name every code the command can raise and only real flags.
import { readdir, readFile } from 'node:fs/promises';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { commandRegistry, usageText } from '../commands/index.js';

const source = join(import.meta.dirname, '..');
const docs = join(source, '../../../docs/quickstart');
const languages = ['local-runs.md', 'local-runs.vi.md'];

/** Codes only other commands raise. */
const otherCommands: Record<string, true> = {
  catalog_conflict: true,
  catalog_tree_refused: true,
  exploration_failed: true,
  locator_policy_violation: true,
  origin_not_allowed: true,
  playwright_unavailable: true,
  seed_unreadable: true,
  manifest_environment_revision_invalid: true,
  manifest_input_too_large: true,
  manifest_output_exists: true,
  manifest_output_unwritable: true,
  manifest_path_outside_root: true,
  manifest_plan_member_unexercised: true,
  manifest_report_invalid: true,
  manifest_report_unreadable: true,
  manifest_shards_invalid: true,
  manifest_target_env_duplicate: true,
  manifest_target_env_invalid: true,
  manifest_test_duplicate: true,
  manifest_unreadable: true,
  manifest_variant_invalid: true,
  manifest_variant_unrepresentable: true,
  manifest_variant_unsupported: true,
  // Raised by `runs exec` / `manifests build`, not by `evidgate run`.
  child_spawn_failed: true,
  manifest_shard_missing: true,
  // Raised only for a program that asks the uploader for a sensitivity.
  sensitivity_unconfirmed: true,
};

/** Codes a local run shows that these sources do not raise: the server's and the reporter's. */
const outsideCodes = ['run_closed', 'unknown_execution_key', 'attachment_upload_failed'];

/** Every code written as a literal in the CLI's own sources. */
async function sourceCodes(): Promise<string[]> {
  const files = (await readdir(source, { recursive: true })).filter(
    (name) => name.endsWith('.ts') && !/\.(test|testing)\.ts$/.test(name),
  );
  const texts = await Promise.all(files.map((name) => readFile(join(source, name), 'utf8')));
  const literal = /(?:\bcode: |Code = |Code\(|spoolError\()'([a-z_]+)'/g;
  const codes = texts.flatMap((text) => [...text.matchAll(literal)].map((match) => match[1] ?? ''));
  return [...new Set([...codes, ...outsideCodes])].filter((code) => !(code in otherCommands));
}

describe.each(languages)('%s', (name) => {
  it('Docs_EveryCodeTheRunCanRaise_HasARow', async () => {
    const text = await readFile(join(docs, name), 'utf8');
    const codes = await sourceCodes();

    expect(codes).toContain('script_not_selected');
    expect(codes.filter((code) => !text.includes(`| \`${code}\` |`))).toEqual([]);
  });

  it('Docs_EveryCommandLine_UsesRealFlags', async () => {
    const text = await readFile(join(docs, name), 'utf8');
    const lines = [...text.matchAll(/```bash\n([\s\S]*?)```/g)].flatMap((block) =>
      (block[1] ?? '').split('\n').filter((line) => line.startsWith('evidgate ')),
    );

    expect(lines.length).toBeGreaterThan(0);
    for (const line of lines) {
      const [, verb = '', ...rest] = line.split(' ');
      // Everything after `--` is the wrapped command's own argv, not our flags.
      const terminator = rest.indexOf('--');
      const words = terminator === -1 ? rest : rest.slice(0, terminator);
      // Commands are one or two words (`run`, `scripts pull`).
      const command = commandRegistry[`${verb} ${words[0] ?? ''}`] ?? commandRegistry[verb];
      expect(command, line).toBeDefined();
      const unknown = words
        .filter((word) => word.startsWith('--'))
        .filter((word) => !(word.slice(2) in (command?.options ?? {})))
        .filter((word) => !usageText.includes(word));
      expect(unknown, line).toEqual([]);
    }
  });
});
