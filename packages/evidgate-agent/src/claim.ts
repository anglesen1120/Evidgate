// The shape of a claim's answer, checked before the agent acts on it.
export interface ClaimedJob {
  readonly jobId: string;
  readonly leaseId: string;
  readonly epoch: number;
  readonly expiresAt: string;
  readonly heartbeatMs: number;
  /** Unchecked: `checkJobSpec` decides whether it may run. */
  readonly spec: unknown;
  /** The producer slot this job delivers to, and its place in the run's manifest. */
  readonly producerId: string;
  readonly shard: number;
  readonly manifestHash: string;
  /** Artifact kinds the organisation has switched off. */
  readonly disabledKinds: readonly string[];
  /** Attempt numbers of this lease start after this one. */
  readonly attemptOffset: number;
}

export const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const producerPattern = /^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$/;
const manifestHashPattern = /^sha256:[0-9a-f]{64}$/;
const maxShard = 256;
// The server's largest configured interval is 600 s.
const maxHeartbeatSeconds = 3600;

/** The job of a claim answer, `null` for an idle pool, or undefined when the answer breaks the contract. */
export function readClaim(data: unknown): ClaimedJob | null | undefined {
  if (!isRecord(data) || !('job' in data)) {
    return undefined;
  }
  const job = data.job;
  if (job === null) {
    return null;
  }
  if (!isRecord(job)) {
    return undefined;
  }
  const { job_id, lease_id, epoch, expires_at, heartbeat_interval_seconds, job_spec } = job;
  if (
    !isUuid(job_id) ||
    !isUuid(lease_id) ||
    !isCount(epoch) ||
    !isDateTime(expires_at) ||
    !isCount(heartbeat_interval_seconds) ||
    heartbeat_interval_seconds > maxHeartbeatSeconds ||
    job_spec === undefined
  ) {
    return undefined;
  }
  const slot = readSlot(job);
  if (slot === undefined) {
    return undefined;
  }
  return {
    ...slot,
    jobId: job_id,
    leaseId: lease_id,
    epoch,
    expiresAt: expires_at,
    heartbeatMs: heartbeat_interval_seconds * 1000,
    spec: job_spec,
  };
}

type Slot = Pick<
  ClaimedJob,
  'producerId' | 'shard' | 'manifestHash' | 'disabledKinds' | 'attemptOffset'
>;

function readSlot(job: Readonly<Record<string, unknown>>): Slot | undefined {
  const { producer_id, shard, manifest_hash, disabled_kinds, attempt_offset } = job;
  if (
    typeof producer_id !== 'string' ||
    !producerPattern.test(producer_id) ||
    !isCount(shard) ||
    shard > maxShard ||
    typeof manifest_hash !== 'string' ||
    !manifestHashPattern.test(manifest_hash) ||
    !Array.isArray(disabled_kinds) ||
    !disabled_kinds.every((kind): kind is string => typeof kind === 'string') ||
    typeof attempt_offset !== 'number' ||
    !Number.isSafeInteger(attempt_offset) ||
    attempt_offset < 0
  ) {
    return undefined;
  }
  return {
    producerId: producer_id,
    shard,
    manifestHash: manifest_hash,
    disabledKinds: disabled_kinds,
    attemptOffset: attempt_offset,
  };
}

export function isRecord(value: unknown): value is Readonly<Record<string, unknown>> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function isUuid(value: unknown): value is string {
  return typeof value === 'string' && uuidPattern.test(value);
}

function isCount(value: unknown): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= 1;
}

export function isDateTime(value: unknown): value is string {
  return typeof value === 'string' && !Number.isNaN(Date.parse(value));
}
