namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>
/// The statements of claim, heartbeat and cancel. Liveness is decided by the database clock. Every path locks the job
/// row before its lease row, so no two of them can wait on each other.
/// </summary>
internal static class JobLeaseSql
{
    // The lease is locked with its job: one that a heartbeat extended meanwhile is checked again and left alone.
    // A claim passes its pool, frees up to @batch expired leases in no fixed order and skips a job another writer
    // holds; the sweep names one job and waits for that writer, so a busy job is still freed on this fire.
    private const string ExpiredRows = """
        with expired as (
            select j.id as job_id, l.id as lease_id, l.service_identity_id, l.epoch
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

    private const string FreeExpiredRows = """

        ),
        ended as (
            update public.job_lease l set outcome = 'expired'
              from expired e
             where l.org_id = @org_id and l.id = e.lease_id
        ),
        moved as (
            update public.job j
               set state = case when j.side_effecting or j.epoch >= @max_leases then 'lost' else 'queued' end
              from expired e
             where j.org_id = @org_id and j.id = e.job_id
         returning j.id, j.run_id, j.state
        )
        select m.id as "JobId", m.run_id as "RunId", r.project_id as "ProjectId", m.state as "State",
               e.epoch as "Epoch", e.service_identity_id as "HolderId"
          from moved m
          join expired e on e.job_id = m.id
          join public.run r on r.org_id = @org_id and r.id = m.run_id
        """;

    internal const string ExpireLeases = ExpiredRows + " skip locked" + FreeExpiredRows;

    internal const string ExpireNamedLease = ExpiredRows + FreeExpiredRows;

    // The share lock on the run makes a cancel either wait for this claim or hide the run's jobs from it.
    internal const string NextQueued = """
        select j.id as "JobId", j.run_id as "RunId", r.project_id as "ProjectId", j.job_spec_hash as "JobSpecHash"
          from public.job j
          join public.run r on r.org_id = j.org_id and r.id = j.run_id
         where j.org_id = @org_id and j.pool_id = @pool_id and j.state = 'queued'
           and (j.queue_timeout_at is null or j.queue_timeout_at > now())
           and r.state not in ('complete', 'incomplete', 'canceled')
           and exists (select 1 from public.agent_pool p
                        where p.org_id = j.org_id and p.id = j.pool_id and p.state = 'active')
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

    internal const string Lease = """
        with claimed as (
            update public.job j
               set state = 'leased', epoch = j.epoch + 1,
                   execution_timeout_at = now() + make_interval(secs => @execution_seconds)
             where j.org_id = @org_id and j.id = @job_id and j.state = 'queued'
         returning j.id, j.org_id, j.epoch, j.execution_timeout_at
        )
        insert into public.job_lease
               (id, org_id, job_id, service_identity_id, epoch, leased_at, heartbeat_at, expires_at)
        select @lease_id, c.org_id, c.id, @identity_id, c.epoch, now(), now(),
               least(now() + make_interval(secs => @lease_seconds), c.execution_timeout_at)
          from claimed c
        returning epoch as "Epoch", expires_at as "ExpiresAt"
        """;

    internal const string LockJob = """
        select j.run_id as "RunId", r.project_id as "ProjectId", j.state as "State", j.epoch as "Epoch"
          from public.job j
          join public.run r on r.org_id = j.org_id and r.id = j.run_id
         where j.org_id = @org_id and j.pool_id = @pool_id and j.id = @job_id
           for update of j
        """;

    // Read after the job lock, in its own statement, so it sees what the lock holder before us committed.
    internal const string HeldLease = """
        select service_identity_id as "IdentityId", epoch as "Epoch", outcome as "Outcome",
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
