// What the collection of a job's files, the delivery of its results and the job runner pass to each
// other.
import { defaultSpoolMaxBytes, type Bearer } from '@evidgate/cli/shared';

/** The API a job's results go to, signed with the agent's own token. */
export interface DeliveryServer {
  readonly apiUrl: string;
  readonly bearer: Bearer;
}

/** What became of one attachment request of the job's reporter. */
export type ArtifactOutcome =
  | { readonly artifactId: string }
  /** Not uploaded; the event names no artifact for it. */
  | { readonly skipped: string };

export interface Collection {
  /** By the placeholder id the reporter put into its events. */
  readonly artifacts: ReadonlyMap<string, ArtifactOutcome>;
  /** Files the policy did not allow or that were over a cap. */
  readonly violations: number;
}

export const emptyCollection: Collection = Object.freeze({ artifacts: new Map(), violations: 0 });

/**
 * The outbound copy adds `job_id` and `epoch` to every event, so a raw spool just under its cap
 * needs more room than the cap once copied.
 */
export const outboundMaxBytes = 2 * defaultSpoolMaxBytes;
