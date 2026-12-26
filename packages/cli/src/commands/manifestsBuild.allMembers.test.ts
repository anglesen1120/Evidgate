// `manifests build --all-members` and `--producer-kind`: every plan member is planned with empty
// parameters through the shared walk and emitter, the output names report keys for each shard,
// and a refusal writes no file.
import { access, readFile } from 'node:fs/promises';
import { join } from 'node:path';

import { computeExecutionKey } from '@evidgate/variant';
import { beforeEach, describe, expect, it } from 'vitest';

import { loadPackagedContractSchemas } from '../packagedSchemas.js';
import { resetSecrets } from '../redact.js';

import {
  member,
  page,
  report,
  revision,
  stubFetch,
  useBuildSpec,
} from './manifestsBuild.testing.js';

import type { BuildFixture } from './manifestsBuild.testing.js';
import type { SuiteRevisionExecutionPlanMember } from '@evidgate/sdk';

interface Manifest {
  readonly planned_executions: readonly {
    readonly case_revision_id: string;
    readonly variant: { readonly params: Record<string, string> };
    readonly target_env: string;
  }[];
  readonly shard_plan: {
    readonly shards: readonly {
      readonly shard_id: string;
      readonly from_index: number;
      readonly to_index: number;
      readonly producer_hint?: string;
    }[];
  };
}

const { setup, run, refusal } = useBuildSpec();

const membersOf = (count: number) => Array.from({ length: count }, (_, i) => member(i + 1));

function allMembersArgs(fixture: BuildFixture, out = fixture.out, extra: string[] = []): string[] {
  return [
    'manifests',
    'build',
    '--suite-revision',
    revision,
    '--all-members',
    '--out',
    out,
    ...extra,
  ];
}

/** Serves `members` in pages of `size`, following the cursor the command sends back. */
function pagedPlan(members: readonly SuiteRevisionExecutionPlanMember[], size: number) {
  return stubFetch((call) => {
    const start = Number(new URL(call.url).searchParams.get('cursor') ?? 0);
    const next = start + size < members.length ? String(start + size) : null;
    return Response.json(page(members.slice(start, start + size), next));
  });
}

async function manifestAt(path: string): Promise<Manifest> {
  return JSON.parse(await readFile(path, 'utf8')) as Manifest;
}

beforeEach(() => {
  resetSecrets();
});

describe('manifests build --all-members', () => {
  it('plans_every_member_of_a_multi_page_plan_deterministically', async () => {
    const members = membersOf(1_100);
    const fixture = await setup();
    const second = join(fixture.root, 'again.json');
    const stub = pagedPlan(members, 500);

    const first = await run(fixture, stub.fetchImpl, allMembersArgs(fixture));
    const again = await run(fixture, stub.fetchImpl, allMembersArgs(fixture, second));

    expect([first.code, again.code]).toEqual([0, 0]);
    expect(stub.calls).toHaveLength(6);
    const text = await readFile(fixture.out, 'utf8');
    expect(await readFile(second, 'utf8')).toBe(text);
    expect(loadPackagedContractSchemas().validate('manifest.v1', text).errors).toEqual([]);
    expect((await manifestAt(fixture.out)).planned_executions).toEqual(
      members.map((m) => ({
        case_revision_id: m.case_revision_id,
        variant: { params: {} },
        target_env: 'default',
      })),
    );
  });

  it('names_the_key_of_every_planned_execution_of_each_shard', async () => {
    // 42 executions in 2 shards: shard-2 starts in the middle of a member's two targets.
    const members = membersOf(21);
    const fixture = await setup();
    const extra = ['--target-env', 'staging', '--target-env', 'prod', '--shards', '2', '--json'];
    const stub = pagedPlan(members, 8);

    const outcome = await run(fixture, stub.fetchImpl, allMembersArgs(fixture, fixture.out, extra));

    expect(outcome.code).toBe(0);
    const summary = JSON.parse(outcome.stdout.join('')) as Record<string, unknown>;
    expect(Object.keys(summary)).toEqual([
      'manifest',
      'executions',
      'suite_revision_id',
      'report_keys',
    ]);
    const manifest = await manifestAt(fixture.out);
    expect(manifest.shard_plan.shards.map((s) => s.from_index)).toEqual([0, 21]);
    const annotations = new Map(members.map((m) => [m.case_revision_id, m]));
    expect(summary['report_keys']).toEqual(
      manifest.shard_plan.shards.map((shard) => ({
        shard_id: shard.shard_id,
        execution_keys: manifest.planned_executions
          .slice(shard.from_index, shard.to_index)
          .map((planned) => {
            const found = annotations.get(planned.case_revision_id);
            return computeExecutionKey(
              found?.annotation_id ?? '',
              found?.variant_hash ?? '',
              planned.target_env,
            );
          }),
      })),
    );
  });

  it('prints_one_key_line_per_shard_and_keys_on_the_annotation_id', async () => {
    // Inputs of the `basic` vector (fixtures/execution-key/vectors.json) with the empty variant;
    // the key was computed independently of the CLI.
    const pinned = {
      ...member(1),
      annotation_id: '0198f3c2-7a41-7c9e-8b1d-2f6a5e4d3c10',
    };
    const fixture = await setup();
    const extra = ['--target-env', 'staging', '--shards', 'per-execution'];
    const stub = pagedPlan([pinned, member(2)], 500);

    const outcome = await run(fixture, stub.fetchImpl, allMembersArgs(fixture, fixture.out, extra));

    expect(outcome.code).toBe(0);
    const second = computeExecutionKey(member(2).annotation_id, member(2).variant_hash, 'staging');
    expect(outcome.stdout.join('')).toBe(
      `manifest=${fixture.out} executions=2 suite_revision_id=${revision}\n` +
        'report_execution_key shard=shard-1 execution_key=f5fb1db3532cc85b4dceded4704513630014c41b2886959db78e37cc5419a301\n' +
        `report_execution_key shard=shard-2 execution_key=${second}\n`,
    );
  });
});

describe('manifests build --producer-kind', () => {
  const kind = 'pytest-junitxml';

  it('writes_the_hint_on_every_shard_in_all_members_mode', async () => {
    const fixture = await setup();
    const extra = ['--shards', '3', '--producer-kind', kind];
    const stub = pagedPlan(membersOf(4), 500);

    const outcome = await run(fixture, stub.fetchImpl, allMembersArgs(fixture, fixture.out, extra));

    expect(outcome.code).toBe(0);
    const { shard_plan } = await manifestAt(fixture.out);
    expect(shard_plan.shards.map((s) => s.producer_hint)).toEqual([kind, kind, kind]);
  });

  it('adds_only_the_hint_to_a_playwright_build_and_names_no_report_keys', async () => {
    const members = membersOf(2);
    const plain = await setup({ text: report(members) });
    const hinted = await setup({ text: report(members) });
    const stub = pagedPlan(members, 500);
    const flags = ['--shards', '2', '--json'];

    const bare = await run(plain, stub.fetchImpl, [...plain.args, ...flags]);
    const marked = await run(hinted, stub.fetchImpl, [
      ...hinted.args,
      ...flags,
      '--producer-kind',
      'a'.repeat(64),
    ]);

    expect([bare.code, marked.code]).toEqual([0, 0]);
    expect(marked.stdout.join('')).not.toContain('report_keys');
    const before = await readFile(plain.out, 'utf8');
    expect(before).not.toContain('producer_hint');
    const after = await manifestAt(hinted.out);
    expect(after.shard_plan.shards.map((s) => s.producer_hint)).toEqual([
      'a'.repeat(64),
      'a'.repeat(64),
    ]);
    expect((await readFile(hinted.out, 'utf8')).replaceAll(/,"producer_hint":"a+"/g, '')).toBe(
      before,
    );
  });
});

describe('manifests build --all-members refusals', () => {
  it('refuses_a_parameterized_plan_and_names_at_most_20_members', async () => {
    const members = [
      member(1),
      ...Array.from({ length: 23 }, (_, i) => member(i + 2, { browser: 'chromium' })),
    ];
    const fixture = await setup();
    const { outcome } = await refusal(
      'manifest_variant_unsupported',
      () => Response.json(page(members)),
      { ...fixture, args: allMembersArgs(fixture) },
    );

    const stderr = outcome.stderr.join('');
    expect(stderr).toContain(`annotation=${members[1]?.annotation_id} variant=sha256:`);
    expect(stderr).not.toContain(`annotation=${member(1).annotation_id}`);
    expect(stderr).not.toContain(`annotation=${members[21]?.annotation_id}`);
    expect(stderr).toContain('(3 more)');
    await expect(access(fixture.out)).rejects.toThrow();
  });

  it('refuses_an_empty_plan', async () => {
    const fixture = await setup();

    await refusal('manifest_plan_invalid', () => Response.json(page([])), {
      ...fixture,
      args: allMembersArgs(fixture),
    });

    await expect(access(fixture.out)).rejects.toThrow();
  });

  it.each([
    ['--all-members with --playwright-list', ['--all-members', '--playwright-list', 'list.json']],
    ['neither source', []],
    ['a repeated --all-members', ['--all-members', '--all-members']],
    ['an uppercase producer kind', ['--all-members', '--producer-kind', 'Pytest']],
    ['a producer kind starting with a digit', ['--all-members', '--producer-kind', '1a']],
    ['an underscore in the producer kind', ['--all-members', '--producer-kind', 'a_b']],
    ['an empty producer kind', ['--all-members', '--producer-kind', '']],
    ['a 65-character producer kind', ['--all-members', '--producer-kind', 'a'.repeat(65)]],
    ['a repeated producer kind', ['--all-members', '--producer-kind=a', '--producer-kind=a']],
  ])('refuses_%s_as_usage_before_any_request', async (_label, flags) => {
    const fixture = await setup();
    const args = ['manifests', 'build', '--suite-revision', revision, '--out', fixture.out];

    const { stub } = await refusal('usage', () => Response.json(page()), {
      ...fixture,
      args: [...args, ...flags],
    });

    expect(stub.calls).toHaveLength(0);
    await expect(access(fixture.out)).rejects.toThrow();
  });
});
