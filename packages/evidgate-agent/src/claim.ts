// The shape of a claim's answer, checked before the agent acts on it.
export interface ClaimedJob {
  readonly jobId: string;
  readonly leaseId: string;
  readonly epoch: number;
  readonly expiresAt: string;
  readonly heartbeatMs: number;
  /** Unchecked: `checkJobSpec` decides whether it may run. */
  readonly spec: unknown;
}

export const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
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
  return {
    jobId: job_id,
    leaseId: lease_id,
    epoch,
    expiresAt: expires_at,
    heartbeatMs: heartbeat_interval_seconds * 1000,
    spec: job_spec,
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
