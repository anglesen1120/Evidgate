namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>
/// The statements of the generation reads and the cancel: keyset page, one detail, the locked row, and the two
/// cancel edges. They name the org and the project; none returns requirement, intake or model text.
/// </summary>
internal static class AuthoringGenerationQuerySql
{
    /// <summary>One newest-first page of a project's generations, `(created_at desc, id desc)` with equal instants kept apart by the id.</summary>
    internal const string List = """
        select g.id, g.action, g.state, g.outcome_code as OutcomeCode, g.model_tier as ModelTier,
               g.cost_micro as CostMicro, g.cache_hit as CacheHit, g.created_at as CreatedAt
          from public.authoring_generation g
         where g.org_id = @org_id
           and g.project_id = @project_id
           and (@action::text is null or g.action = @action)
           and (@state::text is null or g.state = @state)
           and g.created_at >= coalesce(@from_at::timestamptz, '-infinity'::timestamptz)
           and g.created_at < coalesce(@to_at::timestamptz, 'infinity'::timestamptz)
           and (@after_created_at::timestamptz is null
                or (g.created_at, g.id) < (@after_created_at::timestamptz, @after_id::uuid))
         order by g.created_at desc, g.id desc
         limit @limit
        """;

    /// <summary>One generation of the project, with every column the detail reports; JSON text stays text.</summary>
    internal const string Detail = """
        select g.id, g.version, g.action, g.state, g.outcome_code as OutcomeCode,
               g.progress::text as Progress, g.cache_hit as CacheHit, g.cost_micro as CostMicro,
               g.created_at as CreatedAt, g.started_at as StartedAt, g.finished_at as FinishedAt,
               g.ai_run_id as AiRunId, g.ai_settings_ref::text as AiSettingsRef,
               g.role_profile_ref::text as RoleProfileRef, g.prompt_version as PromptVersion,
               g.output_schema_version as OutputSchemaVersion, g.model, g.model_tier as ModelTier,
               g.input_hash as InputHash, g.output_refs::text as OutputRefs,
               g.accepted_refs::text as AcceptedRefs, g.error::text as Error,
               g.input_refs::text as InputRefs
          from public.authoring_generation g
         where g.org_id = @org_id
           and g.project_id = @project_id
           and g.id = @id
        """;

    /// <summary>The requirement versions a generation pinned, read by id in the organization and project.</summary>
    internal const string RequirementPins = """
        select v.requirement_id as "RequirementId",
               v.id as "VersionId",
               v.version_no as "VersionNo"
          from public.requirement_version v
         where v.org_id = @org_id
           and v.project_id = @project_id
           and v.id = any(@ids)
        """;

    /// <summary>Live rows of the organization created before one row, capped at the point where the wait is already long.</summary>
    internal const string LiveAhead = """
        select count(*)::int
          from (select 1
                  from public.authoring_generation g
                 where g.org_id = @org_id
                   and g.state in ('queued', 'running')
                   and (g.created_at, g.id) < (@created_at::timestamptz, @id::uuid)
                 limit @bound) as ahead
        """;

    /// <summary>The row a cancel decides on, locked for the rest of the transaction.</summary>
    internal const string LockForCancel = """
        select g.state
          from public.authoring_generation g
         where g.org_id = @org_id
           and g.project_id = @project_id
           and g.id = @id
           for update
        """;

    /// <summary>Queued to canceled: nothing was reserved or sent, so the cost is zero and the row is finished.</summary>
    internal const string CancelQueued = """
        update public.authoring_generation
           set state = 'canceled', outcome_code = 'canceled', cost_micro = 0, finished_at = @now
         where org_id = @org_id
           and id = @id
           and state = 'queued'
        """;

    /// <summary>Running to canceled: the call may have been sent, so the cost stays null until the run records it.</summary>
    internal const string CancelRunning = """
        update public.authoring_generation
           set state = 'canceled', outcome_code = 'canceled', finished_at = @now
         where org_id = @org_id
           and id = @id
           and state = 'running'
        """;

    /// <summary>One row of the generation list.</summary>
    internal sealed class ListRow
    {
        /// <summary>The generation id.</summary>
        public Guid Id { get; init; }

        /// <summary>The requested action.</summary>
        public string Action { get; init; } = string.Empty;

        /// <summary>The row's state.</summary>
        public string State { get; init; } = string.Empty;

        /// <summary>The outcome code, or null.</summary>
        public string? OutcomeCode { get; init; }

        /// <summary>The routed tier.</summary>
        public string ModelTier { get; init; } = string.Empty;

        /// <summary>The cost in micro-credits, or null.</summary>
        public long? CostMicro { get; init; }

        /// <summary>Whether the run was answered from the cache.</summary>
        public bool CacheHit { get; init; }

        /// <summary>When the row was queued.</summary>
        public DateTime CreatedAt { get; init; }
    }

    /// <summary>One pinned requirement version resolved by id.</summary>
    internal sealed class PinRow
    {
        /// <summary>The requirement.</summary>
        public Guid RequirementId { get; init; }

        /// <summary>The version.</summary>
        public Guid VersionId { get; init; }

        /// <summary>The version number.</summary>
        public int VersionNo { get; init; }
    }

    /// <summary>One row of the generation detail, as the select names it.</summary>
    internal sealed class DetailRow
    {
        /// <summary>The generation id.</summary>
        public Guid Id { get; init; }

        /// <summary>The run's input references, as stored JSON.</summary>
        public string InputRefs { get; init; } = "{}";

        /// <summary>The row version, the ETag of the route.</summary>
        public int Version { get; init; }

        /// <summary>The requested action.</summary>
        public string Action { get; init; } = string.Empty;

        /// <summary>The row's state.</summary>
        public string State { get; init; } = string.Empty;

        /// <summary>The outcome code, or null.</summary>
        public string? OutcomeCode { get; init; }

        /// <summary>The progress object as JSON text.</summary>
        public string Progress { get; init; } = "{}";

        /// <summary>Whether the run was answered from the cache.</summary>
        public bool CacheHit { get; init; }

        /// <summary>The cost in micro-credits, or null.</summary>
        public long? CostMicro { get; init; }

        /// <summary>When the row was queued.</summary>
        public DateTime CreatedAt { get; init; }

        /// <summary>When the run started, or null while queued.</summary>
        public DateTime? StartedAt { get; init; }

        /// <summary>When the row settled, or null while live.</summary>
        public DateTime? FinishedAt { get; init; }

        /// <summary>The LLM call id, or null for a no-call outcome.</summary>
        public Guid? AiRunId { get; init; }

        /// <summary>The pinned settings snapshot as JSON text.</summary>
        public string AiSettingsRef { get; init; } = "{}";

        /// <summary>The pinned profile snapshot as JSON text.</summary>
        public string RoleProfileRef { get; init; } = "{}";

        /// <summary>The prompt version.</summary>
        public string PromptVersion { get; init; } = string.Empty;

        /// <summary>The output schema version.</summary>
        public string OutputSchemaVersion { get; init; } = string.Empty;

        /// <summary>The routed model.</summary>
        public string Model { get; init; } = string.Empty;

        /// <summary>The routed tier.</summary>
        public string ModelTier { get; init; } = string.Empty;

        /// <summary>The input digest.</summary>
        public string InputHash { get; init; } = string.Empty;

        /// <summary>The draft references as JSON text.</summary>
        public string OutputRefs { get; init; } = "[]";

        /// <summary>The accepted references as JSON text, or null before acceptance.</summary>
        public string? AcceptedRefs { get; init; }

        /// <summary>The error object as JSON text, or null.</summary>
        public string? Error { get; init; }
    }
}
