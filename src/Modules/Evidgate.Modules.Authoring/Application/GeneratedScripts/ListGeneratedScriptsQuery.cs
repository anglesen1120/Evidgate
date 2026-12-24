using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Queries;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>One keyset page of a project's generated scripts, newest first by <c>(created_at, id)</c> descending.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="State">Optional filter: <c>draft</c>, <c>active</c>, <c>flaky</c> or <c>retired</c>.</param>
/// <param name="CaseId">Optional filter: the manual test case the script was generated from.</param>
/// <param name="RevisionState">Optional filter: <c>none</c> or <c>approved</c>.</param>
/// <param name="Cursor">The opaque cursor of the previous page, or null for the first page.</param>
/// <param name="Limit">The page size the route already bounded (1..100).</param>
/// <param name="RequestError">The first edge validation error, answered after authorization.</param>
internal sealed record ListGeneratedScriptsQuery(
    Guid ProjectId,
    string? State,
    Guid? CaseId,
    string? RevisionState,
    string? Cursor,
    int Limit,
    Error? RequestError = null) : IQuery<Result<GeneratedScriptListResponse>>;

/// <summary>Handler of <see cref="ListGeneratedScriptsQuery"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="stability">The stability summaries of the page.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class ListGeneratedScriptsQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ScriptStabilityEvaluator stability) : IQueryHandler<ListGeneratedScriptsQuery, Result<GeneratedScriptListResponse>>
{
    private static readonly string[] States = ["draft", "active", "flaky", "retired"];
    private static readonly string[] RevisionStates = ["none", "approved"];

    /// <inheritdoc />
    public async ValueTask<Result<GeneratedScriptListResponse>> Handle(
        ListGeneratedScriptsQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ListGeneratedScriptsQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<GeneratedScriptListResponse>(scopeError);
        }

        if (query.RequestError is { } requestError)
        {
            return Result.Failure<GeneratedScriptListResponse>(requestError);
        }

        var (cursor, invalid) = ParseFilter(query.State, query.RevisionState, query.Cursor);
        if (invalid is not null)
        {
            return Result.Failure<GeneratedScriptListResponse>(invalid);
        }

        var orgId = scopes.Require().OrgId;
        if (await db.ScalarAsync<int?>(AuthoringManualCaseReadSql.ProjectExists, new { project_id = query.ProjectId }, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            return Result.Failure<GeneratedScriptListResponse>(AuthoringRules.ProjectNotFound);
        }

        var rows = await db.QueryAsync<GeneratedScriptRow>(
            GeneratedScriptSql.ScriptPage,
            new
            {
                org_id = orgId,
                project_id = query.ProjectId,
                state = query.State,
                case_id = query.CaseId,
                revision_state = query.RevisionState,
                cursor_at = cursor?.At,
                cursor_id = cursor?.Id,
                take = query.Limit + 1,
            },
            cancellationToken).ConfigureAwait(false);

        var page = rows.Take(query.Limit).ToList();
        var nextCursor = rows.Count > query.Limit
            ? KeysetCursor.EncodeDescending(page[^1].CreatedAt, page[^1].ScriptId)
            : null;

        var summaries = await stability.SummariesAsync([.. page.Select(row => row.ScriptId)], cancellationToken)
            .ConfigureAwait(false);

        return Result.Success(new GeneratedScriptListResponse(
            [.. page.Select(row => ToItem(row, summaries[row.ScriptId]))],
            nextCursor));
    }

    /// <summary>The page position of valid state and revision filters and cursor, or why the request is refused.</summary>
    private static ((DateTimeOffset At, Guid Id)? Cursor, Error? Invalid) ParseFilter(
        string? state,
        string? revisionState,
        string? rawCursor)
    {
        if (state is not null && !States.Contains(state, StringComparer.Ordinal))
        {
            return (null, Error.Invalid("state is one of draft, active, flaky or retired", [new ErrorDetail("/state", "value_invalid")]));
        }

        if (revisionState is not null && !RevisionStates.Contains(revisionState, StringComparer.Ordinal))
        {
            return (null, Error.Invalid(
                "revision_state is one of none or approved",
                [new ErrorDetail("/revision_state", "value_invalid")]));
        }

        if (AuthoringEndpointText.Blank(rawCursor) is not { } encoded)
        {
            return (null, null);
        }

        return KeysetCursor.TryDecodeDescending(encoded, out var at, out var id)
            ? ((at, id), null)
            : (null, Error.Invalid("cursor is the opaque next_cursor of the previous page", [new ErrorDetail("/cursor", "value_invalid")]));
    }

    private static GeneratedScriptListItemDto ToItem(GeneratedScriptRow row, ScriptStabilitySummaryDto summary) => new(
        row.ScriptId,
        new GeneratedScriptCaseRefDto(row.ManualTestCaseId, row.Code, row.ManualCaseVersionNo),
        row.EnvironmentName,
        row.State,
        row.BoundCount,
        row.UnboundCount,
        row.NotApplicableCount,
        row.LintState,
        row.CreatedAt,
        row.HasRevision ? "approved" : "none",
        summary);
}
