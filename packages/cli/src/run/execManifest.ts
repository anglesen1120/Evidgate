// Reads the manifest file `runs exec --manifest` names: it must be a valid manifest.v1, its
// shard plan must hold the given shard, and its optional `shard_max_duration` goes through
// the one shared bounds check. Every refusal happens before the child starts.
import { readManifestFile } from '../commands/manifestsUpload.js';
import { CliError } from '../errors.js';
import { loadPackagedContractSchemas } from '../packagedSchemas.js';

import { checkShardMaxDuration } from './shardLimit.js';

/** The limit an exec manifest declares; `limitSeconds` is absent when it declares none. */
export interface ExecManifestLimit {
  readonly limitSeconds?: number;
}

/** The manifest shape the schema already guarantees, narrowed to the field read here. */
interface ManifestShardPlan {
  readonly shard_plan: {
    readonly shards: readonly unknown[];
    readonly shard_max_duration?: number;
  };
}

export async function readExecManifestLimit(
  path: string,
  shard: number,
): Promise<ExecManifestLimit> {
  const bytes = await readManifestFile(path);
  const text = new TextDecoder().decode(bytes);
  const validation = loadPackagedContractSchemas().validate('manifest.v1', text);
  if (validation.errors.length > 0) {
    throw new CliError('the --manifest file is not a valid manifest.v1', {
      code: 'manifest_invalid',
      details: validation.errors.slice(0, 10).map((error) => `${error.path} ${error.reason}`),
    });
  }
  const parsed = JSON.parse(text) as ManifestShardPlan;
  // The server's producer `shard-<n>` is the n-th shard by position; a manifest's own
  // `shard_id` may be any id, so only the position is checked here.
  if (shard < 1 || shard > parsed.shard_plan.shards.length) {
    throw new CliError(`the manifest has no shard ${String(shard)}`, {
      code: 'manifest_shard_missing',
      hint: 'pass the --shard index the manifest was built for',
    });
  }
  const raw = parsed.shard_plan.shard_max_duration;
  if (raw === undefined) return {};
  return { limitSeconds: checkShardMaxDuration(raw, 'the manifest shard_max_duration') };
}
