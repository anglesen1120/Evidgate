using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// One proposed locator change as the reads answer it. The page outline the candidate was made from and the script
/// text are never part of it: the patch file is reached through <paramref name="PatchArtifactId"/>.
/// </summary>
/// <param name="Id">The candidate id.</param>
/// <param name="ProjectId">The project of the incident.</param>
/// <param name="IncidentId">The incident the candidate answers.</param>
/// <param name="State">The stored state; <c>expired</c> only once a writer stored it.</param>
/// <param name="Strategy"><c>role</c>, <c>label</c>, <c>testid</c> or <c>text</c>: how the new locator is written.</param>
/// <param name="CandidateHash">The digest an approval binds to.</param>
/// <param name="BaseScriptRevision">The approved script revision the patch changes.</param>
/// <param name="BaseContentHash">The content hash of that revision.</param>
/// <param name="ContextHash">The incident context the candidate was made from.</param>
/// <param name="RuleVersion">The rules that made it.</param>
/// <param name="StepNo">The step of the script whose locator changes.</param>
/// <param name="OldLocator">The stored locator object that stops matching.</param>
/// <param name="NewLocator">The stored locator object that replaces it.</param>
/// <param name="PatchArtifactId">The stored patch file.</param>
/// <param name="Uniqueness"><c>proven</c> or <c>not_proven</c>.</param>
/// <param name="Confidence">0 to 1, three decimals.</param>
/// <param name="RetrievalRefs">The earlier similar incidents the candidate was weighed against.</param>
/// <param name="ExpiresAt">When an unapproved candidate stops being offered.</param>
/// <param name="CreatedAt">When it was proposed.</param>
/// <param name="Version">The row version.</param>
internal sealed record HealingCandidateView(
    Guid Id,
    Guid ProjectId,
    Guid IncidentId,
    string State,
    string Strategy,
    string CandidateHash,
    Guid BaseScriptRevision,
    string BaseContentHash,
    string ContextHash,
    string RuleVersion,
    int StepNo,
    JsonElement OldLocator,
    JsonElement NewLocator,
    Guid PatchArtifactId,
    string Uniqueness,
    decimal Confidence,
    JsonElement RetrievalRefs,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    int Version);

/// <summary>A cursor page of candidates, newest first.</summary>
/// <param name="Items">The page.</param>
/// <param name="NextCursor">Opaque position of the next page, or null on the last one.</param>
internal sealed record HealingCandidatePage(IReadOnlyList<HealingCandidateView> Items, string? NextCursor);

/// <summary>The stored row: the jsonb members arrive as text and become documents in <see cref="ToView"/>.</summary>
internal sealed record HealingCandidateRow(
    Guid Id,
    Guid ProjectId,
    Guid IncidentId,
    string State,
    string Strategy,
    string CandidateHash,
    Guid BaseScriptRevision,
    string BaseContentHash,
    string ContextHash,
    string RuleVersion,
    int StepNo,
    string OldLocator,
    string NewLocator,
    Guid PatchArtifactId,
    string Uniqueness,
    decimal Confidence,
    string RetrievalRefs,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    int Version)
{
    internal HealingCandidateView ToView() => new(
        Id, ProjectId, IncidentId, State, Strategy, CandidateHash, BaseScriptRevision, BaseContentHash, ContextHash,
        RuleVersion, StepNo, Document(OldLocator), Document(NewLocator), PatchArtifactId, Uniqueness, Confidence,
        Document(RetrievalRefs), ExpiresAt, CreatedAt, Version);

    private static JsonElement Document(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

/// <summary>The filter of one candidate list read; the page size and its bounds are the incident list's (00 §9.1).</summary>
internal static class HealingCandidateListRules
{
    /// <summary>The states the table's check admits; a filter on any other value is 422.</summary>
    internal static readonly string[] States =
    [
        "proposed", "validated", "approved", "applied", "rejected", "insufficient_evidence", "expired", "revoked",
    ];

    /// <summary>Null when <paramref name="state"/> is absent or a storable state.</summary>
    internal static Error? Validate(string? state) =>
        state is not null && !States.Contains(state, StringComparer.Ordinal)
            ? Error.Invalid("state has an invalid value", [new ErrorDetail("state", "invalid_value")])
            : null;
}

/// <summary>
/// The Dapper statements over <c>public.healing_candidate</c>. The explicit <c>org_id</c> and <c>project_id</c>
/// predicates are the access path of <c>healing_candidate_project_list</c>; a state filter is its own statement so the
/// planner reads <c>healing_candidate_project_state</c> in page order instead of sorting what the state matched.
/// The order is the indexes': newest first, <c>id</c> ascending for ties, so the next page continues at an equal
/// timestamp by a larger id.
/// </summary>
internal static class HealingCandidateSql
{
    private const string Columns = """
        id, project_id, incident_id, state, strategy, candidate_hash, base_script_revision, base_content_hash,
        context_hash, rule_version, step_no, old_locator::text as old_locator, new_locator::text as new_locator,
        patch_artifact_id, uniqueness, confidence, retrieval_refs::text as retrieval_refs, expires_at, created_at,
        version
        """;

    private const string ProjectRows = "select " + Columns + """

          from public.healing_candidate
         where org_id = @org_id::uuid and project_id = @project_id::uuid
        """;

    private const string StateFilter = """

           and state = @state::text
        """;

    private const string AfterCursor = """

           and created_at <= @cursor_created_at::timestamptz
           and (created_at < @cursor_created_at::timestamptz or id > @cursor_id::uuid)
        """;

    private const string Tail = """

         order by created_at desc, id
         limit @take
        """;

    internal const string FirstPage = ProjectRows + Tail;

    internal const string NextPage = ProjectRows + AfterCursor + Tail;

    internal const string FirstPageByState = ProjectRows + StateFilter + Tail;

    internal const string NextPageByState = ProjectRows + StateFilter + AfterCursor + Tail;

    internal const string ById = "select " + Columns + """

          from public.healing_candidate
         where org_id = @org_id::uuid and id = @id::uuid
        """;
}

/// <summary>The module's read path over <c>healing_candidate</c>, inside the caller's read-only tenant transaction.</summary>
internal sealed class HealingCandidateReadStore(ITenantDb db, ITenantScopeAccessor scopes)
{
    /// <summary>One keyset page: <paramref name="take"/> rows (the caller asks for one more than it returns).</summary>
    internal async Task<IReadOnlyList<HealingCandidateView>> ListAsync(
        Guid projectId,
        string? state,
        (DateTimeOffset CreatedAt, Guid Id)? after,
        int take,
        CancellationToken cancellationToken)
    {
        var sql = (state is null, after is null) switch
        {
            (true, true) => HealingCandidateSql.FirstPage,
            (true, false) => HealingCandidateSql.NextPage,
            (false, true) => HealingCandidateSql.FirstPageByState,
            (false, false) => HealingCandidateSql.NextPageByState,
        };

        var rows = await db
            .QueryAsync<HealingCandidateRow>(
                sql,
                new
                {
                    org_id = scopes.Require().OrgId,
                    project_id = projectId,
                    state,
                    cursor_created_at = after?.CreatedAt,
                    cursor_id = after?.Id,
                    take,
                },
                cancellationToken)
            .ConfigureAwait(false);
        return [.. rows.Select(row => row.ToView())];
    }

    /// <summary>The candidate, or null when no row of this tenant has the id.</summary>
    internal async Task<HealingCandidateView?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        var row = await db
            .QuerySingleOrDefaultAsync<HealingCandidateRow>(
                HealingCandidateSql.ById,
                new { org_id = scopes.Require().OrgId, id },
                cancellationToken)
            .ConfigureAwait(false);
        return row?.ToView();
    }
}
