namespace Evidgate.BuildingBlocks.Persistence.Tasks;

/// <summary>
/// The statement behind the parse queue's fair claim. It lives apart from <see cref="TaskQueueSql"/> so the batch claim
/// every other queue runs stays untouched, and it is one constant because the plan proof runs
/// <c>EXPLAIN</c> on the very text production runs.
/// </summary>
public static class ParseQueueSql
{
    /// <summary>
    /// Takes the lease of one due row: the row of the org whose turn it is, among the orgs that have due work and
    /// fewer than <c>@per_org_cap</c> live leases. The caller holds the queue's advisory lock, so no other claimer
    /// runs this statement meanwhile and the live-lease count it reads is the count it leaves behind.
    ///
    /// <para>
    /// Orgs with waiting rows are found by a loose index scan (one probe per org on <c>task_parse_waiting_idx</c>),
    /// so the cost follows the number of orgs, never the size of one org's backlog. The probe orders by the whole
    /// index key, so no narrower index over other queues' open rows can serve it. An org's turn is decided by
    /// how long ago it was last served: the newest <c>updated_at</c> among its rows that have ever been claimed or
    /// leased (<c>version &gt; 1</c>, <c>task_parse_served_idx</c>), never-served orgs first, then the org with the
    /// oldest due row. Inside the org the row is the oldest due one. Live leases are read from
    /// <c>task_active_idx</c>, which holds only the rows in flight.
    /// </para>
    ///
    /// <para>
    /// Rows without an <c>org_id</c> are not part of any turn: the parse task types are tenant tasks. The returned
    /// columns and aliases are those of <see cref="TaskQueueSql.ClaimBatch"/>, so <see cref="TaskClaim"/> binds both.
    /// </para>
    /// </summary>
    public const string FairClaim = """
        with recursive waiting_org(org_id) as (
          (select t.org_id
             from public.task t
            where t.queue = 'parse'
              and t.state in ('queued', 'retry')
            order by t.org_id, t.available_at, t.id
            limit 1)
          union all
          select (select t.org_id
                    from public.task t
                   where t.queue = 'parse'
                     and t.state in ('queued', 'retry')
                     and t.org_id > waiting_org.org_id
                   order by t.org_id, t.available_at, t.id
                   limit 1)
            from waiting_org
           where waiting_org.org_id is not null),
        live_lease as (
          select a.org_id, count(*) as leases
            from public.task a
           where a.queue = 'parse'
             and a.state = 'active'
             and a.locked_until > now()
           group by a.org_id),
        eligible as (
          select w.org_id,
                 due.available_at as oldest_due,
                 (select s.updated_at
                    from public.task s
                   where s.queue = 'parse'
                     and s.org_id = w.org_id
                     and s.version > 1
                   order by s.updated_at desc
                   limit 1) as last_served
            from waiting_org w
           cross join lateral (
                   select t.available_at
                     from public.task t
                    where t.queue = 'parse'
                      and t.org_id = w.org_id
                      and t.state in ('queued', 'retry')
                      and t.attempts < t.max_attempts
                      and t.available_at <= now()
                      and t.task_type = any(@task_types)
                    order by t.available_at, t.id
                    limit 1) due
            left join live_lease l on l.org_id = w.org_id
           where w.org_id is not null
             and coalesce(l.leases, 0) < @per_org_cap),
        turn as (
          select org_id
            from eligible
           order by last_served nulls first, oldest_due, org_id
           limit 1),
        claimed as (
          update public.task
             set state = 'active',
                 locked_until = now() + make_interval(secs => @visibility_timeout),
                 attempts = attempts + 1
           where id in (
                   select t.id
                     from public.task t
                    where t.queue = 'parse'
                      and t.org_id = (select org_id from turn)
                      and t.state in ('queued', 'retry')
                      and t.attempts < t.max_attempts
                      and t.available_at <= now()
                      and t.task_type = any(@task_types)
                    order by t.available_at, t.id
                    limit 1
                      for update skip locked)
           returning id,
                     org_id,
                     queue,
                     task_type,
                     payload::text as payload,
                     idempotency_key,
                     schedule_name,
                     fire_at,
                     state,
                     attempts,
                     max_attempts,
                     available_at,
                     locked_until,
                     version)
        select id as "Id",
               org_id as "OrgId",
               queue as "Queue",
               task_type as "TaskType",
               payload as "Payload",
               idempotency_key as "IdempotencyKey",
               schedule_name as "ScheduleName",
               fire_at as "FireAt",
               state as "State",
               attempts as "Attempts",
               max_attempts as "MaxAttempts",
               available_at as "AvailableAt",
               locked_until as "LockedUntil",
               version as "Version"
          from claimed
        """;

    /// <summary>
    /// Serialises the fair claim of one queue across every worker: the live-lease count and the turn order are read
    /// in one statement under this lock, which is what makes the per-org cap exact instead of a race between two
    /// claimers that both saw one free slot. Taken as its own statement so the claim after it gets a snapshot that
    /// includes the previous holder's commit.
    /// </summary>
    public const string AdvisoryLock = "select pg_advisory_xact_lock(7416, hashtext(@queue))";
}
