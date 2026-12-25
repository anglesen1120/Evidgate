// The artifact policy the job's plan and claim set: which kinds may be collected and how large
// a file may be. The reporter's request is untrusted, so these checks decide, not the request.
import { artifactKindMaxBytes, type ArtifactKind } from '@evidgate/cli/shared';

import type { ClaimedJob } from '../claim.js';
import type { JobPlan } from '../jobspec.js';
import { CollectRefusal } from './refusal.js';

/** `raw_report` is the server's own rendering of a run, never an attachment a job uploads. */
const refusedKind: ArtifactKind = 'raw_report';

export function checkKindPolicy(
  kind: ArtifactKind,
  plan: JobPlan,
  claim: ClaimedJob,
): CollectRefusal | undefined {
  if (kind === refusedKind) {
    return new CollectRefusal('kind_refused', true);
  }
  // The page outline is evidence of the same failed attempt as the trace and holds less than it,
  // so a plan that collects traces collects outlines; the claim can still switch it off.
  const planned: readonly ArtifactKind[] =
    kind === 'a11y_snapshot' ? ['a11y_snapshot', 'trace'] : [kind];
  if (!planned.some((item) => plan.artifactPolicy.kinds.includes(item))) {
    return new CollectRefusal('kind_not_allowed', true);
  }
  if (claim.disabledKinds.includes(kind)) {
    return new CollectRefusal('kind_disabled', true);
  }
  return undefined;
}

export function checkSizePolicy(
  size: number,
  kind: ArtifactKind,
  plan: JobPlan,
): CollectRefusal | undefined {
  if (size === 0) {
    return new CollectRefusal('empty_file', true);
  }
  if (size > plan.artifactPolicy.maxBytes) {
    return new CollectRefusal('over_max_bytes', true);
  }
  const cap = artifactKindMaxBytes[kind];
  if (cap !== undefined && size > cap) {
    return new CollectRefusal('over_kind_cap', true);
  }
  return undefined;
}
