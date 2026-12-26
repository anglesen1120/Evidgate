namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>
/// The statements of claim, heartbeat and cancel. Liveness is decided by the database clock. Every path locks the job
/// row before its lease row, so no two of them can wait on each other.
/// </summary>
internal static class JobLeaseSql
{
    // The lease is locked with its job: one that a heartbeat extended meanwhile is checked again and left alone.
    // This first statement only locks and names the rows; what state each job is left in is decided in the second
    // one, whose fresh snapshot sees a producer slot another writer closed while this one waited for the job lock.
    // A claim passes its pool, frees up to @batch expired leases in no fixed order and skips a job another writer
    // holds; the sweep names one job and waits for that writer, so a busy job is still freed on this fire.
    private const string LockExpiredRows = """
        with expired as (
            select j.id as job_id, l.id as lease_id
              from public.job j
              join public.job_lease l on l.org_id = j.org_id and l.job_id = j.id and l.outcome = 'active'
             where j.org_id = @org_id
               and (@pool_id::uuid is null or j.pool_id = @pool_id::uuid)
               and (@job_id::uuid is null or j.id = @job_id::uuid)
               and j.state in ('leased', 'running')
               and l.expires_at <= now()
             limit @batch
               for update of j, l
        """;

    private const string LockedRowsSql = """

        )
        select job_id as "JobId", lease_id as "LeaseId"
          from expired
        """;

    internal const string LockExpiredLeases = LockExpiredRows + " skip locked" + LockedRowsSql;

    internal const string LockNamedExpiredLease = LockExpiredRows + LockedRowsSql;

    // A job whose producer slot is already closed is finished, not requeued: no agent can finish it any more.
    // Otherwise the old rule: lost when side-effecting or out of leases, requeued when one more try is safe.
    internal const string FreeExpiredLeases = """
        with target as (
            select x.job_id::uuid as job_id, x.lease_id::uuid as lease_id,
                   l.epoch as epoch, coalesce(l.service_identity_id, l.hosted_worker_id) as holder_id,
                   (ps.closed_at is not null) as slot_closed
              from unnest(@job_ids::text[], @lease_ids::text[]) as x(job_id, lease_id)
              join public.job j on j.org_id = @org_id and j.id = x.job_id::uuid
              join public.job_lease l on l.org_id = @org_id and l.id = x.lease_id::uuid and l.outcome = 'active'
              left join public.producer_slot ps
                on ps.org_id = j.org_id and ps.run_id = j.run_id and ps.producer_id = j.shard_id
             where j.state in ('leased', 'running')
               and l.expires_at <= now()
        ),
        ended as (
            update public.job_lease l set outcome = 'expired'
              from target t
             where l.org_id = @org_id and l.id = t.lease_id
        ),
        moved as (
            update public.job j
               set state = case when t.slot_closed then 'finished'
                                when j.side_effecting or j.epoch >= @max_leases then 'lost'
                                else 'queued' end
              from target t
             where j.org_id = @org_id and j.id = t.job_id
            returning j.id, j.run_id, j.state
        )
        select m.id as "JobId", m.run_id as "RunId", r.project_id as "ProjectId", m.state as "State",
               t.epoch as "Epoch", t.holder_id as "HolderId"
          from moved m
          join target t on t.job_id = m.id
          join public.run r on r.org_id = @org_id and r.id = m.run_id
        """;

    // The pool row is the claim's turnstile: it waits (never skips) so a claim at a busy pool cannot report an empty
    // queue, and it is taken before any job row. A key-share holder (a job insert) is not blocked by it.
    internal const string LockPool = """
        select p.state as "State", p.capability::text as "Capability",
               p.execution_profile is not null as "HasProfile", p.concurrency_cap as "Cap"
          from public.agent_pool p
         where p.org_id = @org_id and p.id = @pool_id
           for no key update of p
        """;

    // A statement of its own: inside the locking one it would read the snapshot taken before the lock was granted.
    internal const string PoolProjects = """
        select project_id
          from public.agent_pool_project
         where org_id = @org_id and pool_id = @pool_id
         order by project_id
         limit @max
        """;

    // Counted by state, not by lease end: now() is the transaction start, so a heartbeat that extends a lease while
    // this claim runs would otherwise hide a live holder. Never reads more than the cap.
    internal const string HeldCount = """
        select count(*)::int
          from (select 1
                  from public.job
                 where org_id = @org_id and pool_id = @pool_id and state in ('leased', 'running')
                 limit @cap) held
        """;

    // What an agent needs to send and finalize its shard from the claim answer alone. The event read is a prefix
    // scan of event_run_producer_sequence_key; the attempt read follows the planned-execution and attempt keys.
    internal const string ClaimFacts = """
        select j.shard_id as "ProducerId", s.shard_index as "Shard", m.manifest_hash as "ManifestHash",
               coalesce((select array_agg(k.key order by k.key)
                           from jsonb_each(r.capture_config::jsonb -> 'kinds') k
                          where k.value ->> 'capture_enabled' = 'false'), '{}'::text[]) as "DisabledKinds",
               greatest(
                   coalesce((select max(e.attempt_no)
                               from public.event e
                              where e.org_id = j.org_id and e.run_id = j.run_id and e.producer_id = j.shard_id
                                and not e.stale), 0),
                   coalesce((select max(a.attempt_no)
                               from public.planned_execution pe
                               join public.case_attempt a
                                 on a.org_id = pe.org_id and a.run_id = pe.run_id and a.execution_key = pe.execution_key
                              where pe.org_id = j.org_id and pe.run_id = j.run_id and pe.shard_id = j.shard_id), 0)
               ) as "AttemptOffset"
          from public.job j
          join public.run r on r.org_id = j.org_id and r.id = j.run_id
          join public.manifest m on m.org_id = r.org_id and m.id = r.manifest_id
          left join public.producer_slot s
            on s.org_id = j.org_id and s.run_id = j.run_id and s.producer_id = j.shard_id
         where j.org_id = @org_id and j.id = @job_id
        """;

    // The share lock on the run makes a cancel either wait for this claim or hide the run's jobs from it.
    internal const string NextQueued = """
        select j.id as "JobId", j.run_id as "RunId", r.project_id as "ProjectId", j.job_spec_hash as "JobSpecHash",
               j.capability_requirement::text as "CapabilityRequirement"
          from public.job j
          join public.run r on r.org_id = j.org_id and r.id = j.run_id
         where j.org_id = @org_id and j.pool_id = @pool_id and j.state = 'queued'
           -- A hosted job is never a customer agent's, whatever pool its row carries.
           and j.executor = 'agent'
           and (j.queue_timeout_at is null or j.queue_timeout_at > now())
           and r.state not in ('complete', 'incomplete', 'canceled')
         order by j.created_at, j.id
         limit 1
           for update of j skip locked
           for share of r skip locked
        """;

    // The sweep's expired-lease candidates, oldest expiry first; the keyset lets a failing job be passed once per fire.
    internal const string ExpiredCandidates = """
        select l.expires_at as "ExpiresAt", j.id as "JobId"
          from public.job j
          join public.job_lease l on l.org_id = j.org_id and l.job_id = j.id and l.outcome = 'active'
         where j.org_id = @org_id
           and j.state in ('leased', 'running')
           and l.expires_at <= now()
           and (@after_expires::timestamptz is null
                or (l.expires_at, j.id) > (@after_expires::timestamptz, @after_job::uuid))
         order by l.expires_at, j.id
         limit @batch
        """;

    // Runs already closed whose open jobs the sweep cancels; keyset on the run id so a failing run is passed once.
    internal const string ClosedRunCandidates = """
        select r.id as "RunId", r.project_id as "ProjectId"
          from public.run r
         where r.org_id = @org_id and r.state in ('complete', 'incomplete')
           and (@after_run::uuid is null or r.id > @after_run::uuid)
           and exists (select 1
                         from public.job j
                        where j.org_id = r.org_id and j.run_id = r.id
                          and j.state in ('queued', 'leased', 'running'))
         order by r.id
         limit @batch
        """;

    // The run row is locked before its jobs (the cancel order); a run that left the closed state is left alone.
    internal const string LockClosedRun = """
        select r.id as "RunId", r.project_id as "ProjectId"
          from public.run r
         where r.org_id = @org_id and r.id = @run_id and r.state in ('complete', 'incomplete')
           for share of r skip locked
        """;

    internal const string Discard = """
        update public.job set state = 'unschedulable'
         where org_id = @org_id and id = @job_id and state = 'queued'
        """;

    private const string ClaimedJob = """
        with claimed as (
            update public.job j
               set state = 'leased', epoch = j.epoch + 1,
                   execution_timeout_at = now() + make_interval(secs => @execution_seconds)
             where j.org_id = @org_id and j.id = @job_id and j.state = 'queued'
         returning j.id, j.org_id, j.epoch, j.execution_timeout_at
        )

        """;

    internal const string Lease = ClaimedJob + """
        insert into public.job_lease
               (id, org_id, job_id, service_identity_id, epoch, leased_at, heartbeat_at, expires_at)
        select @lease_id, c.org_id, c.id, @identity_id, c.epoch, now(), now(),
               least(now() + make_interval(secs => @lease_seconds), c.execution_timeout_at)
          from claimed c
        returning epoch as "Epoch", expires_at as "ExpiresAt"
        """;

    // The job's execution limit comes back with the lease: the job token outlives it by a fixed margin.
    internal const string HostedLease = ClaimedJob + """
        insert into public.job_lease
               (id, org_id, job_id, hosted_worker_id, claim_key, epoch, leased_at, heartbeat_at, expires_at)
        select @lease_id, c.org_id, c.id, @worker_id, @claim_key, c.epoch, now(), now(),
               least(now() + make_interval(secs => @lease_seconds), c.execution_timeout_at)
          from claimed c
        returning epoch as "Epoch", expires_at as "ExpiresAt",
                  (select execution_timeout_at from claimed) as "ExecutionTimeoutAt"
        """;

    private const string LockJobRow = """
        select j.run_id as "RunId", r.project_id as "ProjectId", j.state as "State", j.epoch as "Epoch",
               j.finish_reason as "FinishReason"
          from public.job j
          join public.run r on r.org_id = j.org_id and r.id = j.run_id
         where j.org_id = @org_id and j.id = @job_id

        """;

    internal const string LockJob = LockJobRow + "and j.pool_id = @pool_id\n for update of j";

    internal const string LockHostedJob = LockJobRow + "and j.executor = 'hosted'\n for update of j";

    // Read after the job lock, in its own statement, so it sees what the lock holder before us committed.
    internal const string HeldLease = """
        select coalesce(service_identity_id, hosted_worker_id) as "HolderId", epoch as "Epoch", outcome as "Outcome",
               expires_at as "ExpiresAt", expires_at > now() as "Live"
          from public.job_lease
         where org_id = @org_id and job_id = @job_id and id = @lease_id
        """;

    internal const string Extend = """
        update public.job_lease l
           set heartbeat_at = now(),
               expires_at = least(now() + make_interval(secs => @lease_seconds), j.execution_timeout_at)
          from public.job j
         where l.org_id = @org_id and l.id = @lease_id and l.outcome = 'active'
           and j.org_id = l.org_id and j.id = l.job_id
        returning l.expires_at
        """;

    internal const string Complete = """
        update public.job_lease set heartbeat_at = now(), outcome = 'completed'
         where org_id = @org_id and id = @lease_id and outcome = 'active'
        """;

    internal const string SetState = "update public.job set state = @state where org_id = @org_id and id = @job_id";

    // The state and the reason are written together: the database refuses a reason on a job that is not finished.
    internal const string Finish =
        "update public.job set state = 'finished', finish_reason = @reason where org_id = @org_id and id = @job_id";

    internal const string CancelOpen = """
        with open_job as (
            select j.id
              from public.job j
             where j.org_id = @org_id and j.run_id = @run_id and j.state in ('queued', 'leased', 'running')
               for update
        ),
        released as (
            update public.job_lease l set outcome = 'released'
              from open_job o
             where l.org_id = @org_id and l.job_id = o.id and l.outcome = 'active'
        )
        update public.job j set state = 'canceled'
          from open_job o
         where j.org_id = @org_id and j.id = o.id
        returning j.id
        """;
}
