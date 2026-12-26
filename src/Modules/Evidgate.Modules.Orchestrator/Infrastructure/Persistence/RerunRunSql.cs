using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>
/// The SQL of <c>POST /v1/runs/{r}/rerun</c> (05.5.1). Every statement runs inside the caller's tenant transaction;
/// the parent row is locked first so the copied source revision and the selection read the same parent state.
/// </summary>
internal static class RerunRunSql
{
    /// <summary>
    /// The parent row, locked <c>FOR NO KEY UPDATE</c> before anything else is read or written: a concurrent appender
    /// moving the parent's <c>current_evidence_revision_id</c> either committed before this lock or waits until the
    /// rerun commits, so the source revision stored on the child is the one its selection ran against.
    /// </summary>
    internal const string LockParentRun = """
        select r.id,
               r.org_id,
               r.project_id,
               r.manifest_id,
               r.policy_revision_id,
               r.suite_revision_id,
               r.environment_revision_id,
               r.components::text as components,
               r.late_window_minutes,
               ((extract(epoch from (r.collection_deadline_at - r.created_at)) * 1000000)::bigint) as collection_timeout_microseconds,
               r.current_evidence_revision_id,
               r.ref_kind,
               r.ref_name,
               r.pr_number,
               r.head_sha,
               r.base_sha,
               r.trigger_event,
               r.is_fork,
               r.unverified_ref,
               r.origin,
               (select j.pool_id
                  from public.job j
                 where j.org_id = r.org_id
                   and j.run_id = r.id
                 order by j.created_at, j.id
                 limit 1) as agent_pool_id
          from public.run r
         where r.id = @run_id
           and r.org_id = @org_id
         for no key update
        """;

    /// <summary>The shard count the manifest declares: a full rerun opens the same slots, empty shards included.</summary>
    internal const string ManifestShardCount = """
        select jsonb_array_length(m.document -> 'shard_plan' -> 'shards')
          from public.manifest m
         where m.org_id = @org_id
           and m.project_id = @project_id
           and m.id = @manifest_id
        """;

    /// <summary>
    /// The plan of a full rerun is copied, never derived again, so it keeps the execution keys its source was planned
    /// with. The source is the parent, or the nearest ancestor that is not itself a failed subset: a subset holds only
    /// part of the manifest. Rows carry no order: no reader sorts planned executions by id.
    /// </summary>
    internal const string InsertCopiedPlan = """
        with recursive chain as (
            select r.id, r.parent_run_id, r.rerun_scope
              from public.run r
             where r.org_id = @org_id
               and r.id = @parent_run_id
            union all
            select p.id, p.parent_run_id, p.rerun_scope
              from chain c
              join public.run p on p.org_id = @org_id and p.id = c.parent_run_id
             where c.rerun_scope = 'failed_subset'
        )
        insert into public.planned_execution
               (id, org_id, run_id, execution_key, case_revision_id, variant_hash, target_env, shard_id, required)
        select uuidv7(), @org_id, @new_run_id, pe.execution_key, pe.case_revision_id, pe.variant_hash, pe.target_env,
               pe.shard_id, pe.required
          from public.planned_execution pe
         where pe.org_id = @org_id
           and pe.run_id = (select c.id from chain c where c.rerun_scope is distinct from 'failed_subset')
        """;

    /// <summary>
    /// The one set-based selection and insert of a failed-subset rerun: each parent planned execution whose latest
    /// attempt admitted by the parent's source evidence revision (<see cref="FrozenAttemptMembership"/>,
    /// highest <c>attempt_no</c>, the evaluator's admission rule) is <c>failed</c>, <c>timed_out</c>, <c>error</c> or
    /// <c>blocked</c>. A planned key with no admitted attempt is not selected. <c>shard_id</c> and <c>required</c> are
    /// kept, and the distinct shard indexes are returned for slot registration.
    /// </summary>
    internal const string InsertFailedSubsetExecutions = $$"""
        with source as (
            select er.id, er.created_at, er.attempt_watermark
              from public.evidence_revision er
             where er.org_id = @org_id
               and er.run_id = @parent_run_id
               and er.id = @source_evidence_revision_id
        ),
        selected as (
            select pe.execution_key,
                   pe.case_revision_id,
                   pe.variant_hash,
                   pe.target_env,
                   pe.shard_id,
                   pe.required
              from public.planned_execution pe
              join source er on true
              cross join lateral (
                  select a.normalized_status
                    from public.case_attempt a
                   where a.org_id = pe.org_id
                     and a.run_id = pe.run_id
                     and a.execution_key = pe.execution_key
                     and {{FrozenAttemptMembership.Sql}}
                   order by a.attempt_no desc
                   limit 1
              ) latest
             where pe.org_id = @org_id
               and pe.run_id = @parent_run_id
               and latest.normalized_status in ('failed', 'timed_out', 'error', 'blocked')
        ),
        inserted as (
            insert into public.planned_execution
                   (id, org_id, run_id, execution_key, case_revision_id, variant_hash, target_env, shard_id, required)
            select uuidv7(), @org_id, @new_run_id, execution_key, case_revision_id, variant_hash, target_env, shard_id, required
              from selected
            returning shard_id
        )
        select distinct substr(shard_id, 7)::integer as shard_index
          from inserted
         order by shard_index
        """;
}

/// <summary>One locked parent row as <see cref="RerunRunSql.LockParentRun"/> returns it.</summary>
internal sealed class ParentRunRow
{
    public Guid Id { get; set; }

    public Guid OrgId { get; set; }

    public Guid ProjectId { get; set; }

    public Guid ManifestId { get; set; }

    public Guid? PolicyRevisionId { get; set; }

    public Guid SuiteRevisionId { get; set; }

    public Guid EnvironmentRevisionId { get; set; }

    public string Components { get; set; } = "{}";

    public int LateWindowMinutes { get; set; }

    public long CollectionTimeoutMicroseconds { get; set; }

    public Guid? CurrentEvidenceRevisionId { get; set; }

    public string? RefKind { get; set; }

    public string? RefName { get; set; }

    public int? PrNumber { get; set; }

    public string? HeadSha { get; set; }

    public string? BaseSha { get; set; }

    public string? TriggerEvent { get; set; }

    public bool IsFork { get; set; }

    public bool UnverifiedRef { get; set; }

    public string Origin { get; set; } = "unknown";

    /// <summary>The source job's pool when the parent run has a job, so a rerun is an agent run too.</summary>
    public Guid? AgentPoolId { get; set; }
}
