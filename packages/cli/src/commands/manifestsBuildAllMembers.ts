// `manifests build --all-members`: a suite no local list names is planned member by member with
// empty parameters, and the output names planned execution keys, because a raw report upload
// needs one `--execution-key` per file (contracts/cli.md §14.6).
import { computeExecutionKey, normalizeVariant } from '@evidgate/variant';

import { CliError } from '../errors.js';
import type { PlannedExecution } from '../manifestEmit.js';
import { boundedDetails, MAX_DETAILS, type PlanMember } from '../manifestMapping.js';
import { shardDocuments, type ShardCount } from '../manifestShards.js';

/** One `report_keys[]` entry of the `--json` summary. */
export interface ReportKeys {
  readonly shard_id: string;
  readonly execution_keys: readonly string[];
}

/** One execution per plan member; a member with a non-empty variant refuses the whole build. */
export function allMemberExecutions(
  suiteRevisionId: string,
  members: readonly PlanMember[],
): PlannedExecution[] {
  const empty = normalizeVariant({});
  const emptyHash = empty.ok ? empty.hash : undefined;
  const parameterized = members.filter((member) => member.variant_hash !== emptyHash);
  if (parameterized.length > 0) {
    const named = parameterized
      .slice(0, MAX_DETAILS)
      .map((member) => `annotation=${member.annotation_id} variant=${member.variant_hash}`);
    throw new CliError(
      `suite revision ${suiteRevisionId} lists ${parameterized.length} member(s) with variant parameters`,
      {
        code: 'manifest_variant_unsupported',
        hint: 'a parameterized plan needs --playwright-list',
        details: boundedDetails(named, parameterized.length),
      },
    );
  }
  return members.map((member) => ({ caseRevisionId: member.case_revision_id, params: {} }));
}

/**
 * Every planned key of each shard, one per report file it may receive. Planned executions run
 * in member order and then target order, and the ranges are the ones the manifest was cut with.
 */
export function reportKeys(
  members: readonly PlanMember[],
  targetEnvs: readonly string[],
  shards: ShardCount,
): ReportKeys[] {
  const keys = members.flatMap((member) =>
    targetEnvs.map((targetEnv) =>
      computeExecutionKey(member.annotation_id, member.variant_hash, targetEnv),
    ),
  );
  return shardDocuments(keys.length, shards).map((shard) => ({
    shard_id: shard.shard_id,
    execution_keys: keys.slice(shard.from_index, shard.to_index),
  }));
}
