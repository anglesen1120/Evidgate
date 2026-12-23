namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>
/// The statements and Dapper rows of the generation run: the request-time insert and replay read, the locked reads of
/// the run job and the terminal writes. Every statement names the org; none returns requirement, profile or output text
/// except the one intake read the run needs to build its envelope.
/// </summary>
internal static class AuthoringGenerationSql
{
    /// <summary>The row a retried request names again: its hash decides replay or conflict.</summary>
    internal const string ByKey = """
        select g.id, g.request_hash as RequestHash, g.state, g.model_tier as ModelTier, g.model,
               g.cache_hit or (g.state = 'queued' and exists (
                   select 1
                     from public.authoring_generation_cache c
                    where c.org_id = g.org_id and c.project_id = g.project_id and c.cache_key = g.cache_key)) as CacheHit
          from public.authoring_generation g
         where g.org_id = @org_id
           and g.project_id = @project_id
           and g.idempotency_key = @idempotency_key
        """;

    /// <summary>The queued row. A lost race on the idempotency key inserts nothing and returns no row.</summary>
    internal const string Insert = """
        insert into public.authoring_generation
            (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref, output_kind,
             output_schema_version, prompt_version, model_tier, model, input_hash, cache_key, idempotency_key,
             request_hash, requested_by)
        values
            (@id, @org_id, @project_id, @action, cast(@intake_ids as jsonb), cast(@input_refs as jsonb),
             cast(@ai_settings_ref as jsonb), cast(@role_profile_ref as jsonb), @output_kind, @output_schema_version,
             @prompt_version, @model_tier, @model, @input_hash, @cache_key, @idempotency_key, @request_hash,
             @requested_by)
        on conflict (org_id, project_id, idempotency_key) do nothing
        returning id
        """;

    /// <summary>The intake a request names, with the text the envelope is sized from.</summary>
    internal const string IntakeForStart = """
        select i.kind, i.state, i.feature_node_id as FeatureNodeId, i.extracted_text as Text,
               i.extracted_text_hash as TextHash
          from public.authoring_intake i
         where i.org_id = @org_id
           and i.project_id = @project_id
           and i.id = @id
        """;

    /// <summary>The live node a draft will sit under.</summary>
    internal const string LiveNode = """
        select n.title, n.kind
          from public.feature_node n
         where n.org_id = @org_id
           and n.project_id = @project_id
           and n.id = @id
           and n.deleted_at is null
        """;

    /// <summary>The next free position under a node, so drafts land after the items already there.</summary>
    internal const string NextItemPosition = """
        select coalesce(max(i.position) + 1, 0)
          from public.checklist_item i
         where i.org_id = @org_id
           and i.project_id = @project_id
           and i.feature_node_id = @node_id
           and i.deleted_at is null
        """;

    /// <summary>The pinned template of a default-settings run, found by its code, version and digest.</summary>
    internal const string SettingsTemplate = """
        select t.content::text
          from public.ai_settings_template t
         where t.code = @code
           and t.version = @version
           and t.content_hash = @content_hash
        """;

    /// <summary>The head seed version of one role prompt template, for a request that names only the template id.</summary>
    internal const string TemplateHeadLookup = """
        select t.id, t.seed_code, t.seed_version, t.output_kind, t.locale,
               t.profile_defaults::text as profile_defaults
          from public.role_prompt_template t
         where t.id = @id
         order by t.seed_version desc
         limit 1
        """;

    /// <summary>The run's row, locked for the duration of the transaction.</summary>
    internal const string LockRun = """
        select g.id, g.project_id as ProjectId, g.state, g.started_at as StartedAt, g.ai_run_id as AiRunId,
               g.cost_micro as CostMicro, g.requested_by as RequestedBy, g.action, g.output_kind as OutputKind,
               g.output_schema_version as OutputSchemaVersion, g.prompt_version as PromptVersion,
               g.model_tier as ModelTier, g.model, g.input_hash as InputHash, g.cache_key as CacheKey,
               g.intake_ids::text as IntakeIds, g.input_refs::text as InputRefs,
               g.ai_settings_ref::text as AiSettingsRef, g.role_profile_ref::text as RoleProfileRef
          from public.authoring_generation g
         where g.org_id = @org_id
           and g.id = @id
           for update
        """;

    /// <summary>Moves a queued row to running, once.</summary>
    internal const string MarkRunning = """
        update public.authoring_generation
           set state = 'running', started_at = @now, progress = '{"stage": "generate"}'::jsonb
         where org_id = @org_id
           and id = @id
           and state = 'queued'
        """;

    /// <summary>Marks a running row as served from the cache, before its drafts are written.</summary>
    internal const string MarkCacheHit = """
        update public.authoring_generation
           set cache_hit = true
         where org_id = @org_id
           and id = @id
           and state = 'running'
        """;

    /// <summary>One row when the generation is running and marked as served from the cache.</summary>
    internal const string RunningCacheHit = """
        select 1
          from public.authoring_generation
         where org_id = @org_id
           and project_id = @project_id
           and id = @id
           and state = 'running'
           and cache_hit
        """;

    /// <summary>
    /// Settles a running row. Only a running row moves; a row another actor already finished is left as it was.
    /// </summary>
    internal const string Finish = """
        update public.authoring_generation
           set state = @state,
               outcome_code = @outcome_code,
               error = cast(@error as jsonb),
               output_refs = cast(@output_refs as jsonb),
               ai_run_id = @ai_run_id,
               cost_micro = @cost_micro,
               progress = cast(@progress as jsonb),
               finished_at = @now
         where org_id = @org_id
           and id = @id
           and state = 'running'
        """;

    /// <summary>
    /// The one late write a finished row accepts: a run that started and ends with its cost still unknown gets the call
    /// that was in flight and what the ledger says it cost. The call id, when already set, is kept.
    /// </summary>
    internal const string RecordLateCall = """
        update public.authoring_generation
           set ai_run_id = coalesce(ai_run_id, cast(@ai_run_id as uuid)), cost_micro = @cost_micro
         where org_id = @org_id
           and id = @id
           and state in ('failed', 'canceled')
           and started_at is not null
           and cost_micro is null
        """;

    /// <summary>The replay answer of an idempotent start.</summary>
    internal sealed class ReplayRow
    {
        /// <summary>The generation id.</summary>
        public Guid Id { get; init; }

        /// <summary>The hash of the request that created the row.</summary>
        public string RequestHash { get; init; } = string.Empty;

        /// <summary>The row's current state.</summary>
        public string State { get; init; } = string.Empty;

        /// <summary>The routed tier.</summary>
        public string ModelTier { get; init; } = string.Empty;

        /// <summary>Whether the row was answered from the cache.</summary>
        public bool CacheHit { get; init; }

        /// <summary>The routed model id, which prices the receipt.</summary>
        public string Model { get; init; } = string.Empty;
    }

    /// <summary>One live node as the start reads it.</summary>
    internal sealed class LiveNodeRow
    {
        /// <summary>The node title.</summary>
        public string Title { get; init; } = string.Empty;

        /// <summary>The node kind.</summary>
        public string Kind { get; init; } = string.Empty;
    }

    /// <summary>One intake as the start reads it.</summary>
    internal sealed class StartIntakeRow
    {
        /// <summary>The intake kind.</summary>
        public string Kind { get; init; } = string.Empty;

        /// <summary>The intake state.</summary>
        public string State { get; init; } = string.Empty;

        /// <summary>The node the intake was created for, or null.</summary>
        public Guid? FeatureNodeId { get; init; }

        /// <summary>The extracted text, or null while there is none.</summary>
        public string? Text { get; init; }

        /// <summary>The digest of the extracted text.</summary>
        public string? TextHash { get; init; }
    }

    /// <summary>The locked generation row: pins and routing only, never text.</summary>
    internal sealed class RunRow
    {
        /// <summary>The generation id.</summary>
        public Guid Id { get; init; }

        /// <summary>The project the row belongs to.</summary>
        public Guid ProjectId { get; init; }

        /// <summary>The row's state.</summary>
        public string State { get; init; } = string.Empty;

        /// <summary>When the run started, or null while queued.</summary>
        public DateTimeOffset? StartedAt { get; init; }

        /// <summary>The call row of the run, or null.</summary>
        public Guid? AiRunId { get; init; }

        /// <summary>The settled cost, or null while unknown.</summary>
        public long? CostMicro { get; init; }

        /// <summary>The membership that asked, or null for a service credential.</summary>
        public Guid? RequestedBy { get; init; }

        /// <summary>The action.</summary>
        public string Action { get; init; } = string.Empty;

        /// <summary>The output kind.</summary>
        public string OutputKind { get; init; } = string.Empty;

        /// <summary>The output schema version.</summary>
        public string OutputSchemaVersion { get; init; } = string.Empty;

        /// <summary>The prompt version.</summary>
        public string PromptVersion { get; init; } = string.Empty;

        /// <summary>The routed tier.</summary>
        public string ModelTier { get; init; } = string.Empty;

        /// <summary>The routed model id.</summary>
        public string Model { get; init; } = string.Empty;

        /// <summary>The digest of the inputs.</summary>
        public string InputHash { get; init; } = string.Empty;

        /// <summary>The cache identity.</summary>
        public string CacheKey { get; init; } = string.Empty;

        /// <summary>The intake ids as JSON text.</summary>
        public string IntakeIds { get; init; } = "[]";

        /// <summary>The input references as JSON text.</summary>
        public string InputRefs { get; init; } = "{}";

        /// <summary>The pinned settings reference as JSON text.</summary>
        public string AiSettingsRef { get; init; } = "{}";

        /// <summary>The pinned role profile reference as JSON text.</summary>
        public string RoleProfileRef { get; init; } = "{}";
    }
}
