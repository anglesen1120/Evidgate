using System.Globalization;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The current label of an incident. A rule label is a hypothesis, never ground truth.</summary>
/// <param name="Value"><c>product_defect</c>, <c>test_drift</c>, <c>environment</c>, <c>data_issue</c> or <c>unknown</c>.</param>
/// <param name="Source"><c>rule</c>, <c>model</c> or <c>human</c>.</param>
/// <param name="RuleId">The rule that gave it, set only for a rule label.</param>
/// <param name="CreatedAt">When it was given.</param>
internal sealed record IncidentLabelSummary(string Value, string Source, string? RuleId, DateTimeOffset CreatedAt);

/// <summary>One incident as the list answers it: the context's two classifying members, never the masked error text or files.</summary>
/// <param name="Id">The incident id.</param>
/// <param name="ProjectId">The project of the failing run.</param>
/// <param name="RunId">The run the failure belongs to.</param>
/// <param name="AttemptId">The first failing attempt.</param>
/// <param name="CaseId">The failing test case.</param>
/// <param name="CaseRevisionId">The case revision that ran.</param>
/// <param name="ExecutionKey">The planned execution's key (64 lowercase hex).</param>
/// <param name="Engine">The framework that ran the case.</param>
/// <param name="State"><c>open</c>, <c>triaged</c> or <c>closed</c>.</param>
/// <param name="ContextState"><c>pending</c>, <c>complete</c> or <c>partial</c>.</param>
/// <param name="AttemptCount">The failing attempt plus its recorded retries.</param>
/// <param name="CreatedAt">When the incident was recorded.</param>
/// <param name="UpdatedAt">When it last changed.</param>
/// <param name="Version">The row version.</param>
/// <param name="ErrorClass">The failure's class, or null while no context was captured.</param>
/// <param name="LocatorStrategy">How the failed locator was written, or null when none was captured.</param>
/// <param name="Fingerprint">The hash that names this break, or null while none was made or nothing identifies it.</param>
/// <param name="FingerprintVersion">The version of the fingerprint rules, or null while none was made.</param>
internal sealed record IncidentListItem(
    Guid Id,
    Guid ProjectId,
    Guid RunId,
    Guid AttemptId,
    Guid CaseId,
    Guid CaseRevisionId,
    string ExecutionKey,
    string Engine,
    string State,
    string ContextState,
    int AttemptCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int Version,
    string? ErrorClass,
    string? LocatorStrategy,
    string? Fingerprint,
    string? FingerprintVersion,
    [property: JsonIgnore] string? LabelValue,
    [property: JsonIgnore] string? LabelSource,
    [property: JsonIgnore] string? LabelRuleId,
    [property: JsonIgnore] DateTimeOffset? LabelCreatedAt)
{
    /// <summary>The current label, or null while the incident has none.</summary>
    public IncidentLabelSummary? Label => LabelValue is null
        ? null
        : new IncidentLabelSummary(LabelValue, LabelSource!, LabelRuleId, LabelCreatedAt!.Value);
}

/// <summary>One incident as the detail answers it: the list members plus the captured context. Every context member is null for an incident without one.</summary>
/// <param name="Id">The incident id.</param>
/// <param name="ProjectId">The project of the failing run.</param>
/// <param name="RunId">The run the failure belongs to.</param>
/// <param name="AttemptId">The first failing attempt.</param>
/// <param name="CaseId">The failing test case.</param>
/// <param name="CaseRevisionId">The case revision that ran.</param>
/// <param name="ExecutionKey">The planned execution's key (64 lowercase hex).</param>
/// <param name="Engine">The framework that ran the case.</param>
/// <param name="State"><c>open</c>, <c>triaged</c> or <c>closed</c>.</param>
/// <param name="ContextState"><c>pending</c>, <c>complete</c> or <c>partial</c>.</param>
/// <param name="AttemptCount">The failing attempt plus its recorded retries.</param>
/// <param name="CreatedAt">When the incident was recorded.</param>
/// <param name="UpdatedAt">When it last changed.</param>
/// <param name="Version">The row version.</param>
/// <param name="ErrorClass">The failure's class.</param>
/// <param name="LocatorStrategy">How the failed locator was written.</param>
/// <param name="Fingerprint">The hash that names this break.</param>
/// <param name="FingerprintVersion">The version of the fingerprint rules.</param>
/// <param name="ErrorText">The masked first error text, cut at 8192 bytes.</param>
/// <param name="ErrorTextTruncated">Whether the error text was cut.</param>
/// <param name="OldLocator">The masked failed locator value.</param>
/// <param name="OldLocatorName">The masked accessible name of a role locator.</param>
/// <param name="LocatorAction">The action or matcher that used the locator.</param>
/// <param name="DomArtifactId">The failing attempt's ready DOM snapshot.</param>
/// <param name="A11yArtifactId">The failing attempt's ready accessibility snapshot.</param>
/// <param name="TraceArtifactId">The failing attempt's ready trace.</param>
/// <param name="ContextMissing">Sorted codes of what the capture could not provide, or null without a capture.</param>
internal sealed record Incident(
    Guid Id,
    Guid ProjectId,
    Guid RunId,
    Guid AttemptId,
    Guid CaseId,
    Guid CaseRevisionId,
    string ExecutionKey,
    string Engine,
    string State,
    string ContextState,
    int AttemptCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int Version,
    string? ErrorClass,
    string? LocatorStrategy,
    string? Fingerprint,
    string? FingerprintVersion,
    [property: JsonIgnore] string? LabelValue,
    [property: JsonIgnore] string? LabelSource,
    [property: JsonIgnore] string? LabelRuleId,
    [property: JsonIgnore] DateTimeOffset? LabelCreatedAt,
    string? ErrorText,
    bool? ErrorTextTruncated,
    string? OldLocator,
    string? OldLocatorName,
    string? LocatorAction,
    Guid? DomArtifactId,
    Guid? A11yArtifactId,
    Guid? TraceArtifactId,
    string[]? ContextMissing)
{
    /// <summary>The current label, or null while the incident has none.</summary>
    public IncidentLabelSummary? Label => LabelValue is null
        ? null
        : new IncidentLabelSummary(LabelValue, LabelSource!, LabelRuleId, LabelCreatedAt!.Value);
}

/// <summary>A cursor page of incidents, newest first.</summary>
/// <param name="Items">The page.</param>
/// <param name="NextCursor">Opaque position of the next page, or null on the last one.</param>
internal sealed record IncidentPage(IReadOnlyList<IncidentListItem> Items, string? NextCursor);

/// <summary>The filters and bounds of one incident list read; shared by the endpoint binding and the handler.</summary>
internal static class IncidentListRules
{
    internal const int DefaultLimit = 50;
    internal const int MaxLimit = 200;

    internal static readonly string[] States = ["open", "triaged", "closed"];

    /// <summary>Null when <paramref name="state"/> and <paramref name="executionKey"/> are absent or storable values.</summary>
    internal static Error? Validate(string? state, string? executionKey)
    {
        if (state is not null && !States.Contains(state, StringComparer.Ordinal))
        {
            return Invalid("state");
        }

        // 64 lowercase hex, the table's own check; the length test also keeps a long value out of the statement.
        return executionKey is not null && !(executionKey.Length == 64 && executionKey.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
            ? Invalid("execution_key")
            : null;
    }

    /// <summary>Reads <c>?limit=</c>: absent is the default, anything outside 1..200 is 422.</summary>
    internal static Error? LimitError(string? raw, out int limit)
    {
        limit = DefaultLimit;
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 1 || parsed > MaxLimit)
        {
            return Error.Invalid(
                string.Create(CultureInfo.InvariantCulture, $"limit must be an integer between 1 and {MaxLimit} (00 §9.1)"),
                [new ErrorDetail("limit", "out_of_range")]);
        }

        limit = parsed;
        return null;
    }

    private static Error Invalid(string name) =>
        Error.Invalid($"{name} has an invalid value", [new ErrorDetail(name, "invalid_value")]);
}

/// <summary>
/// The Dapper statements over <c>public.incident</c> and its current label (the first failing attempt is stored on it, so the attempt count is that
/// plus the retries in <c>incident_attempt</c>). Both are one statement: FORCE RLS hides other orgs and the
/// explicit <c>org_id</c> predicate is the access path of <c>incident_project_list</c>. The order is that index's:
/// newest first, <c>id</c> ascending for ties, so the next page continues at an equal timestamp by a larger id.
/// </summary>
internal static class IncidentSql
{
    private const string Columns = """
        id, project_id, run_id, attempt_id, case_id, case_revision_id, execution_key, engine, state, context_state,
        (1 + (select count(*) from public.incident_attempt a
               where a.org_id = incident.org_id and a.incident_id = incident.id))::integer as attempt_count,
        created_at, updated_at, version, error_class, locator_strategy, fingerprint, fingerprint_version,
        label_value, label_source, label_rule_id, label_created_at
        """;

    // The jsonb array of codes becomes text[] in the statement itself, in stored order; a null column stays null.
    private const string DetailColumns = Columns + """
        ,
        error_text, error_text_truncated, old_locator, old_locator_name, locator_action,
        dom_artifact_id, a11y_artifact_id, trace_artifact_id,
        case when jsonb_typeof(context_missing) = 'array'
             then array(select c from jsonb_array_elements_text(context_missing) with ordinality as t(c, n) order by n)
        end as context_missing
        """;

    // The incident with its current label, at most one by the partial unique index; its names collide with none above.
    private const string Source = """

          from public.incident
          left join lateral (
               select l.label as label_value, l.label_source, l.rule_id as label_rule_id, l.created_at as label_created_at
                 from public.incident_label l
                where l.org_id = incident.org_id and l.incident_id = incident.id and l.superseded_by is null
               ) as current_label on true
        """;

    private const string Filters = """
           and (@state::text is null or state = @state::text)
           and (@execution_key::text is null or execution_key = @execution_key::text)
        """;

    internal const string FirstPage = "select " + Columns + Source + """

         where org_id = @org_id::uuid and project_id = @project_id::uuid
        """ + Filters + """

         order by created_at desc, id
         limit @take
        """;

    internal const string NextPage = "select " + Columns + Source + """

         where org_id = @org_id::uuid and project_id = @project_id::uuid
        """ + Filters + """

           and created_at <= @cursor_created_at::timestamptz
           and (created_at < @cursor_created_at::timestamptz or id > @cursor_id::uuid)
         order by created_at desc, id
         limit @take
        """;

    internal const string ById = "select " + DetailColumns + Source + """

         where org_id = @org_id::uuid and id = @id::uuid
        """;
}

/// <summary>The module's read path over <c>incident</c>, inside the caller's read-only tenant transaction.</summary>
internal sealed class IncidentReadStore(ITenantDb db, ITenantScopeAccessor scopes)
{
    /// <summary>One keyset page: <paramref name="take"/> rows (the caller asks for one more than it returns).</summary>
    internal Task<IReadOnlyList<IncidentListItem>> ListAsync(
        Guid projectId,
        string? state,
        string? executionKey,
        (DateTimeOffset CreatedAt, Guid Id)? after,
        int take,
        CancellationToken cancellationToken) =>
        db.QueryAsync<IncidentListItem>(
            after is null ? IncidentSql.FirstPage : IncidentSql.NextPage,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                state,
                execution_key = executionKey,
                cursor_created_at = after?.CreatedAt,
                cursor_id = after?.Id,
                take,
            },
            cancellationToken);

    /// <summary>The incident, or null when no row of this tenant has the id.</summary>
    internal Task<Incident?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<Incident>(
            IncidentSql.ById,
            new { org_id = scopes.Require().OrgId, id },
            cancellationToken);
}
