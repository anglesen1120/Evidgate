using System.Text.Json;
using Dapper;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Orchestrator.Application.Queries;

/// <summary>Read one run's state machine position (<c>GET /v1/runs/{r}</c>, 05.3.1 §5, AC7).</summary>
/// <param name="RunId">The run from the route (<c>{r}</c>).</param>
internal sealed record GetRunQuery(Guid RunId) : IQuery<Result<RunStateDto>>;

/// <summary>
/// Handler of <see cref="GetRunQuery"/>: one Dapper read over the ambient tenant scope (00 §5.5 C1/C3/C5), so RLS
/// scopes the row and another tenant's run is the same <c>404 not_found</c> as an unknown id. The body reports the
/// run's state machine position and the identity it records (05.2.2-T1: the <c>ref</c> block and
/// <c>unverified_ref</c>; <c>advisory_only</c> is 05.2.2-T3.2's). The state transitions the write trigger recorded are
/// selected by the same statement as the run row, so the state and the history reported beside it share one snapshot;
/// the releases the run is bound to are one more correlated subquery of it. The route names the run
/// by id alone, so a project-scoped credential asking for a sibling project's run of the same org is that same
/// <c>404 not_found</c>: <see cref="OrchestratorScope.Project"/>'s scope mismatch is mapped to it below, never to
/// <c>403 project_scope_mismatch</c> — the same shape as the module's other read route
/// (<c>GetEnvironmentRevisionQueryHandler</c>, EnvironmentRevisions.cs:246). The only 403 here is the permission
/// stage's: <c>run:read</c> is outside the service-role ceiling (<c>PermissionEvaluator.Service</c>), so a
/// <c>ci_producer</c>/service credential can never hold it and is refused <c>403 forbidden</c>. Reads never write.
/// </summary>
[Permission(Permissions.Run.Read)]
internal sealed class GetRunQueryHandler(
    ITenantDb db,
    ICatalogContracts catalog,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IPermissionEvaluator permissions)
    : IQueryHandler<GetRunQuery, Result<RunStateDto>>
{
    /// <summary>
    /// The one statement of the read: the run's own columns by id, including the identity block 05.2.2-T1 adds
    /// (<c>ref_kind</c>, <c>ref_name</c>, <c>pr_number</c>, <c>head_sha</c>, <c>base_sha</c>, <c>trigger_event</c>,
    /// <c>is_fork</c>, <c>unverified_ref</c>), and the release inputs F44 pins to the same body: the manifest's
    /// <c>manifest_hash</c> through <c>run.manifest_id</c>, the run's own <c>suite_revision_id</c> and
    /// <c>policy_revision_id</c>, the environment revision it locked (<c>environment_revision</c> +
    /// <c>environment</c> through <c>run.environment_revision_id</c>), and one <c>producer_slot</c> aggregate of the
    /// run — its count and its ids in <c>shard_index</c> order, both in the same statement, so the detail
    /// read is never N+1 and its producer order never depends on the heap order the slots happen to have. The same
    /// statement counts the run's late events. Only a canceled run can hold one (admission flags a write as
    /// <c>after_cancel</c> solely against a canceled run, and that state is terminal), so that run-level count skips the
    /// heap scan the flag column would otherwise cost on every state that is not canceled. The state history is
    /// selected here too, as two correlated subqueries of this one statement: a history read by a statement of its own
    /// could see a cancel commit after the run row was read, and serve the old state beside a history that ends canceled.
    /// The release bindings are selected the same way, bounded by <see cref="ReleaseSql.MaxBoundReleases"/>.
    /// Each slot's recorded state and its event counts are one more column of the same statement
    /// (<see cref="ProducerSlotFactsSql.SlotFactsColumn"/>), bounded by <see cref="ProducerSlotFactsSql.MaxProducerSlots"/>
    /// and read in the same <c>shard_index</c> order, at the price of one grouped pass over the run's events whichever
    /// state the run is in — the slot counts are not gated on <c>canceled</c> the way the run-level one above is, so the
    /// detail costs one statement however many shards the run registers, and never one query per slot.
    /// The same slot aggregate carries what each slot declared about honouring the run's capture configuration, so the
    /// <c>capture_control</c> label is derived in the one statement from the slots' values and nothing is stored.
    /// <para>
    /// <c>org_id</c> is left to RLS (the row is readable only inside the caller's tenant scope, and the policy is
    /// <c>FORCE</c>d, 0031), so an unknown id and another tenant's id take the same branch. Every join is on the
    /// composite tenant key its foreign key already uses (0031), so a join can neither widen the row set nor read
    /// another tenant's parent. The <c>project</c> join of the environment-revision read is deliberately absent: the
    /// run's other readers (<c>RunPlanReader</c>, <c>RunEventScopeReader</c>) resolve a run without filtering a
    /// deleted project either.
    /// </para>
    /// </summary>
    internal const string RunStateById = $$"""
        select r.id as run_id, r.project_id, r.state, r.current_evidence_revision_id, r.version, r.purpose,
               r.ref_kind, r.ref_name, r.pr_number, r.head_sha, r.base_sha, r.trigger_event, r.is_fork, r.unverified_ref,
               r.capture_config is not null as capture_config_stored,
               r.parent_run_id, r.rerun_scope,
               agent.pool_key as agent_pool_key,
               hosted.id as hosted_request_id, hosted.script_revision_id as hosted_script_revision_id,
               hosted.host as hosted_host, hosted.port as hosted_port, hosted.job_state as hosted_job_state,
               m.manifest_hash,
               r.suite_revision_id, r.policy_revision_id,
               er.id as environment_revision_id, er.environment_id, e.environment_key, er.revision_no, er.revision_hash,
               coalesce(slots.shard_count, 0) as shard_count,
               coalesce(slots.declared_producers, '{}') as declared_producers,
               slots.capture_uncontrolled,
               slots.capture_controlled,
               {{ProducerSlotFactsSql.SlotFactsColumn}},
               case when r.state = 'canceled'
                    then (select count(*)::integer
                            from public.event ev
                           where ev.org_id = r.org_id and ev.run_id = r.id and ev.after_cancel)
                    else 0 end as after_cancel_events,
               {{RunStateHistorySql.HistoryColumns}},
               {{ReleaseSql.BoundReleasesColumn}}
          from public.run r
          join public.manifest m on m.org_id = r.org_id and m.id = r.manifest_id
          join public.environment_revision er on er.org_id = r.org_id and er.id = r.environment_revision_id
          join public.environment e on e.org_id = er.org_id and e.id = er.environment_id
          left join lateral (
              select count(*)::integer as shard_count,
                     array_agg(p.producer_id order by p.shard_index) as declared_producers,
                     coalesce(bool_or(p.capture_control is false), false) as capture_uncontrolled,
                     count(*) > 0 and bool_and(coalesce(p.capture_control, false)) as capture_controlled
                from public.producer_slot p
               where p.org_id = r.org_id and p.run_id = r.id
          ) slots on true
          left join lateral (
              select ap.pool_key
                from public.job j
                join public.agent_pool ap on ap.org_id = j.org_id and ap.id = j.pool_id
               where j.org_id = r.org_id and j.run_id = r.id
               order by j.created_at, j.id
               limit 1
          ) agent on true
          left join lateral (
              select h.id, h.script_revision_id, o.host, o.port, j.state as job_state
                from public.hosted_run_request h
                join public.hosted_egress_origin o on o.org_id = h.org_id and o.id = h.origin_id
                join public.job j on j.org_id = h.org_id and j.run_id = h.run_id
               where h.org_id = r.org_id and h.run_id = r.id
          ) hosted on true
         where r.id = @run_id
        """;

    /// <summary>Size of the run detail's first page of attempts: the 00 §9.1 default.</summary>
    internal const int ExecutionsPageSize = 50;

    /// <summary>
    /// The run's attempts counted by normalised status in one grouped pass (at most six rows), so the detail's size
    /// does not grow with the test count. <c>org_id</c> is left to RLS.
    /// </summary>
    internal const string AttemptCountsByStatus = """
        select a.normalized_status as status, count(*)::int as total
          from public.case_attempt a
         where a.run_id = @run_id
         group by a.normalized_status
        """;

    private async ValueTask<RunAttemptCounts> ReadCountsAsync(Guid runId, CancellationToken cancellationToken)
    {
        var rows = await db.QueryAsync<AttemptCountRow>(AttemptCountsByStatus, new { run_id = runId }, cancellationToken)
            .ConfigureAwait(false);
        int Of(string status) => rows.FirstOrDefault(r => r.Status == status)?.Total ?? 0;

        return new RunAttemptCounts(
            Of("passed"),
            Of("failed"),
            Of("skipped"),
            Of("timed_out"),
            Of("error"),
            Of("blocked"));
    }

    /// <summary>One group of <see cref="AttemptCountsByStatus"/>.</summary>
    private sealed class AttemptCountRow
    {
        public string Status { get; set; } = string.Empty;

        public int Total { get; set; }
    }

    /// <inheritdoc />
    public async ValueTask<Result<RunStateDto>> Handle(GetRunQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(GetRunQuery));

        var row = await db.QuerySingleOrDefaultAsync<RunStateRow>(
                RunStateById,
                new
                {
                    run_id = query.RunId,
                    bound_release_limit = ReleaseSql.MaxBoundReleases,
                    producer_slot_limit = ProducerSlotFactsSql.MaxProducerSlots,
                },
                cancellationToken)
            .ConfigureAwait(false);
        if (row is null || OrchestratorScope.Project(row.ProjectId, principals, tenant) is not null)
        {
            return Result.Failure<RunStateDto>(RunNotFound);
        }

        var releases = BoundReleasesFromRow(row.BoundReleases);
        var producers = ProducersFromRow(row.ProducerSlots);
        var stateHistory = RunStateHistoryReader.FromRow(row.StateHistoryKnown, row.StateHistory);
        RunAgentPool? agentPool = null;
        if (row.AgentPoolKey is not null)
        {
            var canReadPool = await CanReadAgentPoolAsync(cancellationToken).ConfigureAwait(false);
            agentPool = new RunAgentPool(canReadPool ? row.AgentPoolKey : null);
        }

        var counts = await ReadCountsAsync(row.RunId, cancellationToken).ConfigureAwait(false);
        var executionsPage = await ListRunAttemptsQueryHandler
            .ReadPageAsync(db, catalog, row.ProjectId, row.RunId, cursor: null, ExecutionsPageSize, cancellationToken)
            .ConfigureAwait(false);

        return Result.Success(new RunStateDto(
            row.RunId,
            row.State,
            row.CurrentEvidenceRevisionId,
            row.Version,
            row.Purpose,
            new RunRef(
                row.RefKind,
                row.RefName,
                row.PrNumber,
                row.HeadSha,
                row.BaseSha,
                row.TriggerEvent,
                row.IsFork),
            row.UnverifiedRef,
            row.ManifestHash,
            row.SuiteRevisionId,
            row.PolicyRevisionId,
            new RunEnvironmentRef(
                row.EnvironmentRevisionId,
                row.EnvironmentId,
                row.EnvironmentKey,
                row.RevisionNo,
                row.RevisionHash),
            row.ShardCount,
            [.. row.DeclaredProducers],
            producers,
            releases,
            row.AfterCancelEvents,
            stateHistory,
            counts,
            executionsPage.Value,
            row.CaptureUncontrolled ? "capture_uncontrolled" : row.CaptureControlled ? "controlled" : "unknown",
            row.CaptureConfigStored,
            row.ParentRunId,
            row.RerunScope,
            agentPool,
            HostedFromRow(row)));
    }

    private static HostedRunView? HostedFromRow(RunStateRow row)
    {
        if (row.HostedRequestId is not { } requestId)
        {
            return null;
        }

        var (state, reason) = HostedRun.StateOf(row.HostedJobState!, row.State);
        return new HostedRunView(
            requestId,
            row.HostedScriptRevisionId!.Value,
            new HostedOrigin(row.HostedHost!, row.HostedPort!.Value).Render(),
            state,
            reason);
    }

    private async ValueTask<bool> CanReadAgentPoolAsync(CancellationToken cancellationToken)
    {
        var context = tenant.Require();
        return principals.Current is { } principal
            && (await permissions
                .EvaluateAsync(Permissions.AgentPool.Read, principal, context, cancellationToken)
                .ConfigureAwait(false))
                .IsGranted;
    }

    /// <summary>The bindings column of <see cref="RunStateById"/>: one item per stored binding, already ordered and bounded.</summary>
    private static List<RunReleaseRef> BoundReleasesFromRow(string bound)
    {
        var releases = new List<RunReleaseRef>();
        using var document = JsonDocument.Parse(bound);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            releases.Add(new RunReleaseRef(
                item.GetProperty("release_id").GetGuid(),
                item.GetProperty("release_name").GetString()!,
                item.GetProperty("component_key").GetString()!));
        }

        return releases;
    }

    /// <summary>The slot facts column of <see cref="RunStateById"/>: one item per stored slot, already ordered and bounded.</summary>
    private static List<RunProducerSlot> ProducersFromRow(string slots)
    {
        var producers = new List<RunProducerSlot>();
        using var document = JsonDocument.Parse(slots);
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var expected = item.GetProperty("expected");
            producers.Add(new RunProducerSlot(
                item.GetProperty("producer_id").GetString()!,
                item.GetProperty("identity_state").GetString()!,
                item.GetProperty("finalize_status").GetString()!,
                item.GetProperty("last_sequence").GetInt64(),
                item.GetProperty("count").GetInt64(),
                expected.ValueKind == JsonValueKind.Null ? null : expected.GetInt64(),
                item.GetProperty("stale_epoch_events").GetInt64(),
                item.GetProperty("after_cancel_events").GetInt64()));
        }

        return producers;
    }

    /// <summary>
    /// 404 <c>not_found</c>: no run with that id is visible to this tenant — the same code, message and body for an
    /// unknown id, for another tenant's run (the RLS branch above) and for a sibling project's run of the same org
    /// (the <see cref="OrchestratorScope.Project"/> mismatch, mapped here), so the answer is no existence oracle
    /// (00 §5.4).
    /// </summary>
    private static Error RunNotFound => Error.NotFound("no run with that id is visible to this tenant");

    /// <summary>One row as <see cref="RunStateById"/> returns it (snake_case columns mapped by Dapper).</summary>
    private sealed class RunStateRow
    {
        public Guid RunId { get; set; }

        public Guid ProjectId { get; set; }

        public string State { get; set; } = string.Empty;

        public Guid? CurrentEvidenceRevisionId { get; set; }

        public int Version { get; set; }

        public string Purpose { get; set; } = string.Empty;

        public string? RefKind { get; set; }

        public string? RefName { get; set; }

        public int? PrNumber { get; set; }

        public string? HeadSha { get; set; }

        public string? BaseSha { get; set; }

        public string? TriggerEvent { get; set; }

        public bool IsFork { get; set; }

        public bool UnverifiedRef { get; set; }

        public string ManifestHash { get; set; } = string.Empty;

        public Guid SuiteRevisionId { get; set; }

        public Guid? PolicyRevisionId { get; set; }

        public Guid EnvironmentRevisionId { get; set; }

        public Guid EnvironmentId { get; set; }

        public string EnvironmentKey { get; set; } = string.Empty;

        public int RevisionNo { get; set; }

        public string RevisionHash { get; set; } = string.Empty;

        public int ShardCount { get; set; }

        public string[] DeclaredProducers { get; set; } = [];

        /// <summary>True when any slot declared <c>capture_control</c> false: the document cannot be honoured.</summary>
        public bool CaptureUncontrolled { get; set; }

        /// <summary>True when the run has slots and every one registered a capability that does not declare false.</summary>
        public bool CaptureControlled { get; set; }

        /// <summary>True when the run stored its <c>config.v1</c> document.</summary>
        public bool CaptureConfigStored { get; set; }

        public Guid? ParentRunId { get; set; }

        public string? RerunScope { get; set; }

        /// <summary>The agent pool key of the run's job, or null when the run has no job.</summary>
        public string? AgentPoolKey { get; set; }

        /// <summary>The hosted request the run came from, or null; the four columns below are set with it.</summary>
        public Guid? HostedRequestId { get; set; }

        public Guid? HostedScriptRevisionId { get; set; }

        public string? HostedHost { get; set; }

        public int? HostedPort { get; set; }

        public string? HostedJobState { get; set; }

        /// <summary>The slot facts column of <see cref="ProducerSlotFactsSql.SlotFactsColumn"/>.</summary>
        public string ProducerSlots { get; set; } = "[]";

        public int AfterCancelEvents { get; set; }

        /// <summary>The marker column of <see cref="RunStateHistorySql.HistoryColumns"/>: the run's history is knowable.</summary>
        public bool StateHistoryKnown { get; set; }

        /// <summary>The transitions column of <see cref="RunStateHistorySql.HistoryColumns"/>, oldest first.</summary>
        public string StateHistory { get; set; } = "[]";

        /// <summary>The bindings column of <see cref="ReleaseSql.BoundReleasesColumn"/>.</summary>
        public string BoundReleases { get; set; } = "[]";
    }
}
